using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Documents;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Tests.Documents;

public class DocumentProcessorTests
{
    private sealed class FakeAi : IAiDocumentClient
    {
        public Func<string, IngestResult>? Respond;
        public Exception? Throw;
        public readonly List<(Guid Org, string File, string Body)> Calls = [];

        public async Task<IngestResult> IngestAsync(Guid organizationId, string fileName, Stream content, CancellationToken ct)
        {
            using var reader = new StreamReader(content);
            var body = await reader.ReadToEndAsync(ct);
            Calls.Add((organizationId, fileName, body));
            if (Throw is not null) throw Throw;
            return Respond!(body);
        }
    }

    private static IngestResult Result(int chunks, int dims = DocumentProcessor.EmbeddingDimensions, string model = "bge-m3@test") =>
        new(2, [], 1, model, dims, Enumerable.Range(0, chunks)
            .Select(i => new IngestedChunk(i, $"chunk {i}", "Bank charges", 1 + i, 1 + i, 7, new float[dims], i == 0)).ToList());

    private sealed record Host(string Db, Guid OrgA, Guid OrgB, Guid UserA, DocumentServiceTests.FakeStorage Storage, FakeAi Ai)
    {
        /// <summary>A scope like the worker's: a context whose tenant is the document's organisation, no user.</summary>
        public (AppDbContext db, DocumentProcessor processor) Scope(Guid? org)
        {
            var (db, user) = TestDb.Create(Db);
            user.OrganizationId = org;
            return (db, new DocumentProcessor(db, Storage, Ai, new AuditLogger(db, user), NullLogger<DocumentProcessor>.Instance));
        }
    }

    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var a = new Organization { Name = "A" };
        var b = new Organization { Name = "B" };
        var userA = new User { OrganizationId = a.Id, Email = "a@a.test", FullName = "A", PasswordHash = "x", Role = UserRole.Admin };
        seed.AddRange(a, b, userA);
        await seed.SaveChangesAsync();
        return new Host(name, a.Id, b.Id, userA.Id, new DocumentServiceTests.FakeStorage(), new FakeAi());
    }

    private static async Task<Guid> AddDocument(Host h, Guid org, string text = "policy text", DocumentStatus status = DocumentStatus.Uploaded)
    {
        var (db, _) = TestDb.Create(h.Db);
        var doc = new Document
        {
            OrganizationId = org, FileName = "policy.md", ContentType = "text/markdown", FileHash = Guid.NewGuid().ToString(),
            StoragePath = "", Status = status, UploadedByUserId = h.UserA,
        };
        doc.StoragePath = $"org/{org}/{doc.Id}";
        await h.Storage.PutAsync(doc.StoragePath, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/markdown", default);
        db.Documents.Add(doc);
        await db.SaveChangesAsync();
        return doc.Id;
    }

    private static async Task<Document> Reload(Host h, Guid id)
    {
        var (db, _) = TestDb.Create(h.Db);
        return await db.Documents.IgnoreQueryFilters().SingleAsync(d => d.Id == id);
    }

    [Fact]
    public async Task Success_stores_chunks_under_the_documents_organisation_and_marks_it_ready()
    {
        var h = await NewHost();
        var id = await AddDocument(h, h.OrgA, "bank charges policy");
        h.Ai.Respond = _ => Result(3);

        var (db, processor) = h.Scope(h.OrgA);
        Assert.Equal(ProcessOutcome.Ready, await processor.ProcessAsync(id, default));

        Assert.Equal((h.OrgA, "policy.md", "bank charges policy"), h.Ai.Calls.Single());
        var doc = await Reload(h, id);
        Assert.Equal(DocumentStatus.Ready, doc.Status);
        Assert.Equal(3, doc.ChunkCount);
        Assert.Equal(2, doc.PageCount);
        Assert.Equal("bge-m3@test", doc.EmbeddingModel);
        Assert.NotNull(doc.ProcessedAt);

        var chunks = await db.DocumentChunks.OrderBy(c => c.ChunkIndex).ToListAsync();
        Assert.Equal([0, 1, 2], chunks.Select(c => c.ChunkIndex));
        Assert.All(chunks, c => Assert.Equal(h.OrgA, c.OrganizationId));
        Assert.Contains("\"truncated\":true", chunks[0].Metadata);
        var audit = await db.AuditLogs.SingleAsync(a => a.Action == "DocumentProcessed");
        Assert.Null(audit.UserId); // done by the system, not by a person
    }

    [Fact]
    public async Task Rejected_file_fails_with_the_ai_message()
    {
        var h = await NewHost();
        var id = await AddDocument(h, h.OrgA);
        h.Ai.Throw = new AiDocumentRejectedException("The PDF is password-protected.");

        var (_, processor) = h.Scope(h.OrgA);
        Assert.Equal(ProcessOutcome.Failed, await processor.ProcessAsync(id, default));
        var doc = await Reload(h, id);
        Assert.Equal(DocumentStatus.Failed, doc.Status);
        Assert.Equal("The PDF is password-protected.", doc.ProcessingError);
    }

    [Fact]
    public async Task Unavailable_ai_service_puts_the_document_back_in_the_queue()
    {
        var h = await NewHost();
        var id = await AddDocument(h, h.OrgA);
        h.Ai.Throw = new AiServiceUnavailableException("Embedding model is loading.");

        var (_, processor) = h.Scope(h.OrgA);
        Assert.Equal(ProcessOutcome.RetryLater, await processor.ProcessAsync(id, default));
        Assert.Equal(DocumentStatus.Uploaded, (await Reload(h, id)).Status);
    }

    [Theory]
    [InlineData(0, DocumentProcessor.EmbeddingDimensions, "No text chunks")]
    [InlineData(2, 1536, "wrong size")]
    public async Task Bad_ai_output_is_refused(int chunks, int dims, string message)
    {
        var h = await NewHost();
        var id = await AddDocument(h, h.OrgA);
        h.Ai.Respond = _ => Result(chunks, dims);

        var (db, processor) = h.Scope(h.OrgA);
        Assert.Equal(ProcessOutcome.Failed, await processor.ProcessAsync(id, default));
        Assert.Contains(message, (await Reload(h, id)).ProcessingError);
        Assert.Empty(await db.DocumentChunks.ToListAsync());
    }

    [Fact]
    public async Task Missing_stored_file_fails()
    {
        var h = await NewHost();
        var id = await AddDocument(h, h.OrgA);
        h.Storage.Objects.Clear();

        var (_, processor) = h.Scope(h.OrgA);
        Assert.Equal(ProcessOutcome.Failed, await processor.ProcessAsync(id, default));
        Assert.Equal("The stored file is missing.", (await Reload(h, id)).ProcessingError);
    }

    [Fact]
    public async Task A_scope_for_one_organisation_cannot_process_anothers_document()
    {
        var h = await NewHost();
        var id = await AddDocument(h, h.OrgB);
        h.Ai.Respond = _ => Result(1);

        var (_, processor) = h.Scope(h.OrgA);
        Assert.Equal(ProcessOutcome.Skipped, await processor.ProcessAsync(id, default));
        Assert.Empty(h.Ai.Calls);
        Assert.Equal(DocumentStatus.Uploaded, (await Reload(h, id)).Status);
    }

    [Fact]
    public async Task Reprocessing_replaces_chunks_instead_of_appending()
    {
        var h = await NewHost();
        var id = await AddDocument(h, h.OrgA);
        h.Ai.Respond = _ => Result(3);
        await h.Scope(h.OrgA).processor.ProcessAsync(id, default);

        var (svcDb, user) = TestDb.Create(h.Db);
        user.OrganizationId = h.OrgA;
        user.UserId = h.UserA;
        var service = new DocumentService(svcDb, h.Storage, new AuditLogger(svcDb, user), user, new NoSignal());
        Assert.Equal(ReprocessOutcome.Queued, await service.ReprocessAsync(id, default));
        Assert.Equal(ReprocessOutcome.Busy, await service.ReprocessAsync(id, default));

        h.Ai.Respond = _ => Result(2);
        var (db, processor) = h.Scope(h.OrgA);
        Assert.Equal(ProcessOutcome.Ready, await processor.ProcessAsync(id, default));
        Assert.Equal(2, await db.DocumentChunks.CountAsync());
        Assert.Equal(2, (await service.ChunksAsync(id, default))!.Count);
    }

    [Fact]
    public async Task Pending_lists_all_organisations_oldest_first_and_restart_requeues_interrupted_work()
    {
        var h = await NewHost();
        var first = await AddDocument(h, h.OrgA);
        var second = await AddDocument(h, h.OrgB);
        var interrupted = await AddDocument(h, h.OrgA, status: DocumentStatus.Processing);
        await AddDocument(h, h.OrgA, status: DocumentStatus.Ready);

        var (_, system) = h.Scope(null);
        Assert.Equal([first, second], (await system.PendingAsync(10, default)).Select(p => p.Id));
        Assert.Equal(1, await system.RequeueInterruptedAsync(default));
        Assert.Equal([first, second, interrupted], (await system.PendingAsync(10, default)).Select(p => p.Id));
        Assert.Equal(h.OrgB, (await system.PendingAsync(10, default))[1].OrganizationId);
    }

    private sealed class NoSignal : IDocumentProcessingSignal
    {
        public void Notify() { }
    }
}

public class BackgroundTenantTests
{
    [Fact]
    public void Background_tenant_applies_only_outside_http_requests()
    {
        var background = new BackgroundTenant();
        background.Enter(Guid.NewGuid());
        var accessor = new Microsoft.AspNetCore.Http.HttpContextAccessor();

        Assert.Equal(background.OrganizationId, new ReconAI.API.Security.CurrentUser(accessor, background).OrganizationId);

        // An anonymous request must never inherit the background organisation.
        accessor.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        Assert.Null(new ReconAI.API.Security.CurrentUser(accessor, background).OrganizationId);
    }

    [Fact]
    public void A_background_scope_cannot_switch_organisation()
    {
        var background = new BackgroundTenant();
        background.Enter(Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => background.Enter(Guid.NewGuid()));
    }
}
