using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Answers;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;

namespace ReconAI.Tests.Answers;

public class PolicyAnswerServiceTests
{
    private sealed class FakeAi : IAiAnswerClient
    {
        public Func<AiPolicyAnswer>? Reply;
        public Exception? Throw;
        public (Guid Org, string Question)? Last;

        public Task<AiPolicyAnswer> AnswerPolicyQuestionAsync(Guid organizationId, string question,
            IReadOnlyList<DocumentType>? types, CancellationToken ct)
        {
            Last = (organizationId, question);
            if (Throw is not null) throw Throw;
            return Task.FromResult(Reply!());
        }
    }

    private static AiSource Source(string id, Guid doc, string file) =>
        new(id, Guid.NewGuid(), doc, file, "Policy", null, "3. Approval limits", "text", 0.9, false, $"{file}, section \"3. Approval limits\"");

    private static AiPolicyAnswer Reply(string status, IReadOnlyList<AiClaim> claims, params AiSource[] sources) =>
        new(status, claims, [new AiRejectedClaim("Invented RM9,999 limit.", ["S1"], "number not in cited sources: 9999")], "",
            sources, "fake", "fake-1", "policy-qa-v1", 100, 20, 5);

    private sealed record Host(PolicyAnswerService Service, FakeAi Ai, Guid OrgA, Guid DocA, Guid DocB, string Db);

    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var a = new Organization { Name = "A" };
        var b = new Organization { Name = "B" };
        var user = new User { OrganizationId = a.Id, Email = "o@a.test", FullName = "O", PasswordHash = "x", Role = UserRole.FinanceOfficer };
        Document Doc(Guid org, string file) => new()
        {
            OrganizationId = org, FileName = file, StoragePath = "k", ContentType = "text/markdown", FileHash = Guid.NewGuid().ToString(),
            DocumentType = DocumentType.Policy, Status = DocumentStatus.Ready, UploadedByUserId = user.Id,
        };
        var docA = Doc(a.Id, "POL-03.md");
        var docB = Doc(b.Id, "secret-of-b.md");
        seed.AddRange(a, b, user, docA, docB);
        await seed.SaveChangesAsync();

        var (db, current) = TestDb.Create(name);
        current.OrganizationId = a.Id;
        current.UserId = user.Id;
        var ai = new FakeAi();
        return new Host(new PolicyAnswerService(db, ai, new AuditLogger(db, current), current, NullLogger<PolicyAnswerService>.Instance),
            ai, a.Id, docA.Id, docB.Id, name);
    }

    [Fact]
    public async Task Answer_keeps_checked_claims_marks_cited_sources_and_is_audited()
    {
        var h = await NewHost();
        h.Ai.Reply = () => Reply("answered", [new AiClaim("Above RM5,000.00 the Finance Manager approves.", ["S1"])],
            Source("S1", h.DocA, "POL-03.md"), Source("S2", h.DocA, "POL-03.md"));

        var r = await h.Service.AskAsync(new PolicyQuestionRequest("  Who approves above RM5,000?  "), default);

        Assert.Equal((h.OrgA, "Who approves above RM5,000?"), h.Ai.Last);
        Assert.Equal("answered", r.Status);
        Assert.True(r.RequiresHumanReview);
        Assert.Equal([true, false], r.Sources.Select(s => s.Cited));
        Assert.Single(r.RejectedClaims);

        var (db, user) = TestDb.Create(h.Db);
        user.OrganizationId = h.OrgA;
        var audit = await db.AuditLogs.SingleAsync(a => a.Action == "PolicyQuestion");
        using var details = JsonDocument.Parse(audit.Details!);
        Assert.Equal("fake-1", details.RootElement.GetProperty("Model").GetString());
        Assert.Equal(h.DocA, details.RootElement.GetProperty("CitedDocuments")[0].GetGuid());
    }

    [Fact]
    public async Task Sources_from_another_organisation_are_removed_with_the_claims_that_cite_them()
    {
        var h = await NewHost();
        h.Ai.Reply = () => Reply("answered", [new AiClaim("Leaked policy says X.", ["S1"])],
            Source("S1", h.DocB, "secret-of-b.md"));

        var r = await h.Service.AskAsync(new PolicyQuestionRequest("Who approves?"), default);

        Assert.Empty(r.Sources);
        Assert.Empty(r.Claims);
        Assert.Equal("insufficient_evidence", r.Status);
        Assert.Contains(r.RejectedClaims, c => c.Reason == "cites a source outside your organisation");
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    public async Task Short_questions_are_rejected_without_calling_the_ai(string q)
    {
        var h = await NewHost();
        await Assert.ThrowsAsync<PolicyQuestionValidationException>(() => h.Service.AskAsync(new PolicyQuestionRequest(q), default));
        Assert.Null(h.Ai.Last);
    }

    [Fact]
    public async Task Assistant_outage_is_reported()
    {
        var h = await NewHost();
        h.Ai.Throw = new AiServiceUnavailableException("No LLM is configured.");
        var e = await Assert.ThrowsAsync<AiServiceUnavailableException>(() =>
            h.Service.AskAsync(new PolicyQuestionRequest("Who approves?"), default));
        Assert.Equal("No LLM is configured.", e.Message);
    }
}
