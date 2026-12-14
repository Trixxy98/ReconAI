using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Search;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;

namespace ReconAI.Tests.Search;

public class SearchServiceTests
{
    private sealed class FakeAi : IAiSearchClient
    {
        public List<AiSearchHit> Hits = [];
        public Exception? Throw;
        public (Guid Org, string Query, IReadOnlyList<DocumentType>? Types, int TopK)? Last;

        public Task<AiSearchResult> SearchAsync(Guid organizationId, string query, IReadOnlyList<DocumentType>? types, int topK,
            bool rerank, CancellationToken ct)
        {
            Last = (organizationId, query, types, topK);
            if (Throw is not null) throw Throw;
            return Task.FromResult(new AiSearchResult("bge-m3", "reranker", Hits));
        }
    }

    private static AiSearchHit Hit(Guid doc, string file, int? page = null, string? section = null, double? relevance = 0.9) =>
        new(Guid.NewGuid(), doc, file, "Policy", 0, page, section, "passage text", relevance, 1, null, []);

    private sealed record Host(SearchService Search, FakeAi Ai, Guid OrgA, Guid ReadyA, Guid ProcessingA, Guid ReadyB, string Db);

    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var a = new Organization { Name = "A" };
        var b = new Organization { Name = "B" };
        var user = new User { OrganizationId = a.Id, Email = "o@a.test", FullName = "O", PasswordHash = "x", Role = UserRole.FinanceOfficer };
        Document Doc(Guid org, DocumentStatus status, string file) => new()
        {
            OrganizationId = org, FileName = file, StoragePath = "k", ContentType = "text/markdown", FileHash = Guid.NewGuid().ToString(),
            DocumentType = DocumentType.Policy, Status = status, UploadedByUserId = user.Id,
        };
        var readyA = Doc(a.Id, DocumentStatus.Ready, "POL-01.md");
        var processingA = Doc(a.Id, DocumentStatus.Processing, "draft.md");
        var readyB = Doc(b.Id, DocumentStatus.Ready, "secret-of-b.md");
        seed.AddRange(a, b, user, readyA, processingA, readyB);
        await seed.SaveChangesAsync();

        var (db, current) = TestDb.Create(name);
        current.OrganizationId = a.Id;
        current.UserId = user.Id;
        var ai = new FakeAi();
        return new Host(new SearchService(db, ai, new AuditLogger(db, current), current, NullLogger<SearchService>.Instance),
            ai, a.Id, readyA.Id, processingA.Id, readyB.Id, name);
    }

    [Fact]
    public async Task Tenant_comes_from_the_token_and_results_carry_citations()
    {
        var h = await NewHost();
        h.Ai.Hits = [Hit(h.ReadyA, "POL-01.md", page: 2, section: "2. Charges up to RM50")];

        var r = await h.Search.SearchAsync(new SearchQuery("  bank charges  ", [DocumentType.Policy], TopK: 50), default);

        Assert.Equal((h.OrgA, "bank charges", 20), (h.Ai.Last!.Value.Org, h.Ai.Last.Value.Query, h.Ai.Last.Value.TopK));
        var result = Assert.Single(r.Results);
        Assert.Equal("POL-01.md, p. 2, section \"2. Charges up to RM50\"", result.Citation);
        Assert.True(result.FoundByMeaning);
        Assert.False(result.FoundByKeyword);
    }

    [Fact]
    public async Task Results_for_other_organisations_or_unready_documents_are_dropped()
    {
        var h = await NewHost();
        h.Ai.Hits = [Hit(h.ReadyB, "secret-of-b.md"), Hit(h.ProcessingA, "draft.md"), Hit(h.ReadyA, "POL-01.md"), Hit(Guid.NewGuid(), "ghost.md")];

        var r = await h.Search.SearchAsync(new SearchQuery("bank charges"), default);

        Assert.Equal(["POL-01.md"], r.Results.Select(x => x.FileName));
        var (db, user) = TestDb.Create(h.Db);
        user.OrganizationId = h.OrgA;
        var audit = await db.AuditLogs.SingleAsync(a => a.Action == "DocumentSearch");
        using var details = JsonDocument.Parse(audit.Details!);
        Assert.Equal(3, details.RootElement.GetProperty("Dropped").GetInt32());
        Assert.Equal("bank charges", details.RootElement.GetProperty("Query").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" a ")]
    public async Task Too_short_queries_are_rejected_without_calling_the_ai(string query)
    {
        var h = await NewHost();
        await Assert.ThrowsAsync<SearchValidationException>(() => h.Search.SearchAsync(new SearchQuery(query), default));
        Assert.Null(h.Ai.Last);
    }

    [Fact]
    public async Task Too_long_queries_are_rejected()
    {
        var h = await NewHost();
        await Assert.ThrowsAsync<SearchValidationException>(() =>
            h.Search.SearchAsync(new SearchQuery(new string('x', SearchService.MaxQueryLength + 1)), default));
    }

    [Fact]
    public async Task Ai_outage_is_reported_not_hidden()
    {
        var h = await NewHost();
        h.Ai.Throw = new AiServiceUnavailableException("down");
        await Assert.ThrowsAsync<AiServiceUnavailableException>(() => h.Search.SearchAsync(new SearchQuery("bank charges"), default));
    }

    [Theory]
    [InlineData("a.md", null, null, "a.md")]
    [InlineData("a.pdf", 3, null, "a.pdf, p. 3")]
    [InlineData("a.pdf", 3, "Intro", "a.pdf, p. 3, section \"Intro\"")]
    public void Citation_format_matches_the_ai_service(string file, int? page, string? section, string expected) =>
        Assert.Equal(expected, SearchService.Citation(file, page, section));
}
