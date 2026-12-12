using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Documents;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Tests.Documents;

public class DocumentServiceTests
{
    private sealed class CountingSignal : IDocumentProcessingSignal
    {
        public int Count;
        public void Notify() => Count++;
    }

    private static readonly CountingSignal Signal = new();

    /// <summary>In-memory stand-in for SeaweedFS.</summary>
    internal sealed class FakeStorage : IObjectStorage
    {
        public readonly Dictionary<string, (byte[] Bytes, string ContentType)> Objects = [];
        public bool FailPuts { get; set; }

        public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct)
        {
            if (FailPuts) throw new StorageUnavailableException("down");
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, ct);
            Objects[key] = (ms.ToArray(), contentType);
        }

        public Task<Stream> GetAsync(string key, CancellationToken ct) =>
            Objects.TryGetValue(key, out var o) ? Task.FromResult<Stream>(new MemoryStream(o.Bytes)) : throw new FileNotFoundException(key);

        public Task DeleteAsync(string key, CancellationToken ct)
        {
            Objects.Remove(key);
            return Task.CompletedTask;
        }
    }

    private sealed record Host(AppDbContext Db, DocumentService Docs, FakeStorage Storage, Guid OrgId, DocumentService OtherDocs);

    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var org = new Organization { Name = "Demo" };
        var other = new Organization { Name = "Other" };
        var admin = new User { OrganizationId = org.Id, Email = "admin@demo.test", FullName = "Admin", PasswordHash = "x", Role = UserRole.Admin };
        var otherAdmin = new User { OrganizationId = other.Id, Email = "admin@other.test", FullName = "Other", PasswordHash = "x", Role = UserRole.Admin };
        seed.AddRange(org, other, admin, otherAdmin);
        await seed.SaveChangesAsync();

        var storage = new FakeStorage();
        var (db, user) = TestDb.Create(name);
        user.UserId = admin.Id;
        user.OrganizationId = org.Id;
        var (otherDb, otherUser) = TestDb.Create(name);
        otherUser.UserId = otherAdmin.Id;
        otherUser.OrganizationId = other.Id;
        return new Host(db, new DocumentService(db, storage, new AuditLogger(db, user), user, Signal), storage, org.Id,
            new DocumentService(otherDb, storage, new AuditLogger(otherDb, otherUser), otherUser, Signal));
    }

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj<<>>endobj\n%%EOF\n");
    private static readonly byte[] Text = Encoding.UTF8.GetBytes("Bank charges policy\n\nService charges below RM50 are booked monthly.");

    private static byte[] Docx()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
            w.Write("<w:document/>");
        return ms.ToArray();
    }

    private static Task<UploadOutcome> Upload(DocumentService docs, string name, byte[] bytes, DocumentType type = DocumentType.Policy) =>
        docs.UploadAsync(new UploadDocumentCommand(name, new MemoryStream(bytes), type), default);

    [Fact]
    public async Task Upload_stores_the_file_under_a_tenant_key_and_audits_it()
    {
        var h = await NewHost();
        var outcome = await Upload(h.Docs, "Bank charges policy.pdf", Pdf);

        Assert.Equal(UploadOutcomeKind.Uploaded, outcome.Kind);
        var doc = await h.Db.Documents.SingleAsync();
        Assert.Equal($"org/{h.OrgId}/{doc.Id}", doc.StoragePath);
        Assert.Equal("application/pdf", doc.ContentType);
        Assert.Equal(DocumentStatus.Uploaded, doc.Status);
        Assert.Equal(Pdf.Length, doc.SizeBytes);
        Assert.Equal(Pdf, h.Storage.Objects[doc.StoragePath].Bytes);
        Assert.Single(await h.Db.AuditLogs.Where(a => a.Action == "DocumentUploaded").ToListAsync());

        var content = (await h.Docs.OpenAsync(doc.Id, default))!;
        using var ms = new MemoryStream();
        await content.Content.CopyToAsync(ms);
        Assert.Equal(Pdf, ms.ToArray());
        Assert.Single(await h.Db.AuditLogs.Where(a => a.Action == "DocumentDownloaded").ToListAsync());
    }

    [Theory]
    [InlineData("policy.docx")]
    [InlineData("notes.txt")]
    [InlineData("case.md")]
    public async Task Supported_types_are_accepted(string name)
    {
        var h = await NewHost();
        var bytes = name.EndsWith(".docx") ? Docx() : Text;
        Assert.Equal(UploadOutcomeKind.Uploaded, (await Upload(h.Docs, name, bytes)).Kind);
    }

    [Theory]
    [InlineData("invoice.exe", "MZ\u0090\u0000")]           // extension not allowed
    [InlineData("fake.pdf", "<html>not a pdf</html>")]       // extension lies about the content
    [InlineData("fake.docx", "%PDF-1.7")]
    [InlineData("empty.txt", "")]
    [InlineData("binary.txt", "abc\u0000def")]
    public async Task Disguised_or_unsupported_files_are_rejected_and_nothing_is_stored(string name, string content)
    {
        var h = await NewHost();
        var outcome = await Upload(h.Docs, name, Encoding.Latin1.GetBytes(content));

        Assert.Equal(UploadOutcomeKind.Invalid, outcome.Kind);
        Assert.Empty(h.Storage.Objects);
        Assert.Empty(await h.Db.Documents.ToListAsync());
    }

    [Fact]
    public async Task Invalid_utf8_text_is_rejected()
    {
        var h = await NewHost();
        Assert.Equal(UploadOutcomeKind.Invalid, (await Upload(h.Docs, "x.txt", [0x41, 0xC3, 0x28])).Kind);
    }

    [Fact]
    public async Task Same_file_is_stored_once_per_organisation()
    {
        var h = await NewHost();
        var first = await Upload(h.Docs, "a.pdf", Pdf);
        var again = await Upload(h.Docs, "renamed.pdf", Pdf);

        Assert.Equal(UploadOutcomeKind.Duplicate, again.Kind);
        Assert.Equal(first.Document!.Id, again.ExistingId);
        Assert.Single(h.Storage.Objects);

        // Another organisation may upload the same bytes; it gets its own copy.
        Assert.Equal(UploadOutcomeKind.Uploaded, (await Upload(h.OtherDocs, "a.pdf", Pdf)).Kind);
        Assert.Equal(2, h.Storage.Objects.Count);
    }

    [Fact]
    public async Task Other_organisations_cannot_see_or_download()
    {
        var h = await NewHost();
        var id = (await Upload(h.Docs, "policy.pdf", Pdf)).Document!.Id;

        Assert.Null(await h.OtherDocs.GetAsync(id, default));
        Assert.Null(await h.OtherDocs.OpenAsync(id, default));
        Assert.Empty(await h.OtherDocs.ListAsync(null, null, default));
    }

    [Fact]
    public async Task Storage_failure_saves_nothing()
    {
        var h = await NewHost();
        h.Storage.FailPuts = true;
        await Assert.ThrowsAsync<StorageUnavailableException>(() => Upload(h.Docs, "a.pdf", Pdf));
        Assert.Empty(await h.Db.Documents.ToListAsync());
    }

    [Theory]
    [InlineData("../../etc/passwd.txt", "passwd.txt")]
    [InlineData(@"C:\Users\x\policy.pdf", "policy.pdf")]
    [InlineData("a\u0007b.pdf", "ab.pdf")]
    public void File_names_are_reduced_to_a_safe_base_name(string input, string expected) =>
        Assert.Equal(expected, DocumentService.SafeFileName(input));

    [Fact]
    public async Task List_filters_by_type()
    {
        var h = await NewHost();
        await Upload(h.Docs, "policy.pdf", Pdf, DocumentType.Policy);
        await Upload(h.Docs, "advice.txt", Text, DocumentType.RemittanceAdvice);
        Assert.Equal(["advice.txt"], (await h.Docs.ListAsync(DocumentType.RemittanceAdvice, null, default)).Select(d => d.FileName));
    }
}
