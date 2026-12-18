using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Imports;
using ReconAI.Application.Investigations;
using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Imports;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Tests.Investigations;

public class InvestigationServiceTests
{
    private sealed record Host(
        AppDbContext Db, InvestigationService Service, ReconciliationService Runs, Guid RunId, Guid OrgId, Guid OtherOrgId,
        string Name, FakeAi Ai, DocumentChunk OwnChunk, DocumentChunk OtherChunk);

    /// <summary>Echoes the facts it was sent as records and cites the chunks it is told to return.</summary>
    internal sealed class FakeAi : IAiInvestigationClient
    {
        public List<AiAnalyzeRequest> Requests = [];
        public List<(Guid ChunkId, Guid DocumentId)> Chunks = [];
        public Func<AiAnalyzeRequest, AiAnalysis, AiAnalysis>? Tweak;
        public TaskCompletionSource? Gate;

        public async Task<AiAnalysis> AnalyzeAsync(Guid organizationId, AiAnalyzeRequest r, CancellationToken ct)
        {
            Requests.Add(r);
            if (Gate is not null) await Gate.Task;
            var records = new List<AiRecord> { new("R1", "bank_transaction", "bank", r.Transaction.Id) };
            records.AddRange(r.Candidates.Select((c, i) => new AiRecord($"R{i + 2}", "candidate", "cand", c.Record.Id)));
            var sources = Chunks.Select((c, i) => new AiSource($"S{i + 1}", c.ChunkId, c.DocumentId, $"doc{i}.md", "Policy",
                null, null, "text", 0.9, false, $"doc{i}.md")).ToList();
            var analysis = new AiAnalysis(r.InvestigationId, "analysis_completed",
                new AiStatement("Summary.", ["R1", "S1"]), [new AiStatement("Finding from S2.", ["S2"])],
                r.Candidates.Count > 0 ? [new AiCandidateAssessment("R2", r.Candidates[0].Record.Id, "possible", "Close.", ["R2"])] : [],
                [], ["No remittance advice."], "review_candidate_match", new AiStatement("Reason.", ["R1"]), [], [],
                records, sources, "fake", "fake-1", "investigation-v1", 10, 5, 3);
            return Tweak is null ? analysis : Tweak(r, analysis);
        }
    }

    /// <summary>The synthetic dataset, reconciled for August 2026.</summary>
    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var org = new Organization { Name = "Demo" };
        var other = new Organization { Name = "Other" };
        var user = new User { OrganizationId = org.Id, Email = "officer@demo.test", FullName = "Officer", PasswordHash = "x", Role = UserRole.FinanceOfficer };
        var account = new BankAccount { OrganizationId = org.Id, Name = "Main", BankName = "X", AccountNumber = "111111", Currency = "MYR" };
        DocumentChunk Chunk(Guid orgId)
        {
            var doc = new Document
            {
                OrganizationId = orgId, FileName = "POL-04.md", StoragePath = "k", ContentType = "text/markdown",
                FileHash = Guid.NewGuid().ToString(), DocumentType = DocumentType.Policy, Status = DocumentStatus.Ready,
                UploadedByUserId = user.Id,
            };
            seed.Add(doc);
            return new DocumentChunk { OrganizationId = orgId, DocumentId = doc.Id, ChunkIndex = 0, ChunkText = "policy text" };
        }
        var ownChunk = Chunk(org.Id);
        var otherChunk = Chunk(other.Id);
        seed.AddRange(org, other, user, account, ownChunk, otherChunk);
        await seed.SaveChangesAsync();

        var (db, current) = TestDb.Create(name);
        current.UserId = user.Id;
        current.OrganizationId = org.Id;
        var audit = new AuditLogger(db, current);
        var imports = new ImportService(db, [new CsvTableReader()], audit, current);
        var dir = SyntheticDataset.FindDatasets();
        foreach (var (source, path) in new[]
                 {
                     (TransactionSource.Bank, "bank-statements/synthetic_bank_statement.csv"),
                     (TransactionSource.Cashbook, "cashbook/synthetic_cashbook.csv"),
                 })
            await imports.ImportAsync(new ImportCommand(account.Id, source, path, File.OpenRead(Path.Combine(dir, path)), null), default);

        var runs = new ReconciliationService(db, audit, current);
        var run = await runs.StartAsync(new StartRunCommand(account.Id, new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31)), null, default);
        var ai = new FakeAi { Chunks = [(ownChunk.Id, ownChunk.DocumentId)] };
        return new Host(db, new InvestigationService(db, runs, audit, current, ai, NullLogger<InvestigationService>.Instance),
            runs, run.Summary!.Id, org.Id, other.Id, name, ai, ownChunk, otherChunk);
    }

    private static async Task<ExceptionItem> BankException(Host h, ExceptionType type) =>
        (await h.Runs.ExceptionsAsync(h.RunId, new ExceptionFilter(TransactionSource.Bank, type, 1, 200), null, default))!
        .Items.First();

    [Fact]
    public async Task Amount_mismatch_investigation_shows_the_counterpart_with_the_difference_from_the_database()
    {
        var h = await NewHost();
        var ex = await BankException(h, ExceptionType.AmountMismatch);

        var opened = await h.Service.OpenAsync(new OpenInvestigationCommand(h.RunId, ex.TransactionId), default);
        Assert.Equal(OpenInvestigationOutcomeKind.Created, opened.Kind);

        var d = (await h.Service.GetAsync(opened.InvestigationId!.Value, null, default))!;
        Assert.Equal(InvestigationStatus.Open, d.Status);
        Assert.Equal(ex.Amount, d.BankTransaction.Amount);
        Assert.Equal(ExceptionType.AmountMismatch, d.Exception!.Type);
        var counterpart = Assert.Single(d.Candidates, c => c.Record.Id == ex.CounterpartId);
        Assert.Equal(counterpart.Record.Amount - d.BankTransaction.Amount, counterpart.Facts.AmountDifference);
        Assert.False(counterpart.Facts.AmountEqual);
        Assert.Contains(await h.Db.AuditLogs.ToListAsync(), a => a.Action == "InvestigationOpened");
    }

    [Fact]
    public async Task Opening_twice_returns_the_same_investigation()
    {
        var h = await NewHost();
        var ex = await BankException(h, ExceptionType.BankCharge);
        var first = await h.Service.OpenAsync(new OpenInvestigationCommand(h.RunId, ex.TransactionId), default);
        var second = await h.Service.OpenAsync(new OpenInvestigationCommand(h.RunId, ex.TransactionId), default);

        Assert.Equal(OpenInvestigationOutcomeKind.AlreadyOpen, second.Kind);
        Assert.Equal(first.InvestigationId, second.InvestigationId);
        Assert.Single(await h.Service.ListAsync(h.RunId, default));
    }

    [Fact]
    public async Task Only_unmatched_bank_transactions_of_a_completed_run_can_be_investigated()
    {
        var h = await NewHost();
        var suggested = await h.Db.ReconciliationMatches.FirstAsync(m => m.RunId == h.RunId);
        var cashbookOnly = (await h.Runs.ExceptionsAsync(h.RunId, new ExceptionFilter(TransactionSource.Cashbook), null, default))!.Items[0];

        Assert.Equal(OpenInvestigationOutcomeKind.NotAnException,
            (await h.Service.OpenAsync(new OpenInvestigationCommand(h.RunId, suggested.BankTransactionId), default)).Kind);
        Assert.Equal(OpenInvestigationOutcomeKind.NotAnException,
            (await h.Service.OpenAsync(new OpenInvestigationCommand(h.RunId, cashbookOnly.TransactionId), default)).Kind);
        Assert.Equal(OpenInvestigationOutcomeKind.RunNotFound,
            (await h.Service.OpenAsync(new OpenInvestigationCommand(Guid.NewGuid(), suggested.BankTransactionId), default)).Kind);
    }

    [Fact]
    public async Task Another_organisation_cannot_see_or_open_the_investigation()
    {
        var h = await NewHost();
        var ex = await BankException(h, ExceptionType.AmountMismatch);
        var id = (await h.Service.OpenAsync(new OpenInvestigationCommand(h.RunId, ex.TransactionId), default)).InvestigationId!.Value;

        var (db, other) = TestDb.Create(h.Name);
        other.OrganizationId = h.OtherOrgId;
        other.UserId = Guid.NewGuid();
        var audit = new AuditLogger(db, other);
        var service = new InvestigationService(db, new ReconciliationService(db, audit, other), audit, other, new FakeAi(),
            NullLogger<InvestigationService>.Instance);

        Assert.Null(await service.GetAsync(id, null, default));
        Assert.Empty(await service.ListAsync(null, default));
        Assert.Equal(OpenInvestigationOutcomeKind.RunNotFound,
            (await service.OpenAsync(new OpenInvestigationCommand(h.RunId, ex.TransactionId), default)).Kind);
    }

    private static async Task<Guid> OpenMismatch(Host h)
    {
        var ex = await BankException(h, ExceptionType.AmountMismatch);
        return (await h.Service.OpenAsync(new OpenInvestigationCommand(h.RunId, ex.TransactionId), default)).InvestigationId!.Value;
    }

    [Fact]
    public async Task Analysis_sends_database_facts_and_stores_evidence_recommendation_and_audit()
    {
        var h = await NewHost();
        var id = await OpenMismatch(h);
        var before = (await h.Service.GetAsync(id, null, default))!;

        var outcome = await h.Service.AnalyzeAsync(id, null, default);

        Assert.Equal(AnalyzeOutcomeKind.Completed, outcome.Kind);
        var sent = Assert.Single(h.Ai.Requests);
        Assert.Null(sent.Question);
        Assert.Equal(before.BankTransaction.Amount, sent.Transaction.Amount);
        Assert.Equal(before.Candidates.Select(c => c.Facts.AmountDifference), sent.Candidates.Select(c => c.AmountDifference));
        Assert.Equal("AmountMismatch", sent.Exception!.Type);

        var after = (await h.Service.GetAsync(id, null, default))!;
        Assert.Equal(InvestigationStatus.Investigating, after.Status);
        Assert.Equal("Summary.", after.AiSummary);
        Assert.Equal(1, after.AnalysisCount);
        Assert.Equal("review_candidate_match", after.LatestAnalysis!.SuggestedAction);
        Assert.True(after.LatestAnalysis.RequiresHumanApproval);
        Assert.True(Assert.Single(after.LatestAnalysis.Sources).Cited);

        var evidence = Assert.Single(await h.Db.InvestigationEvidence.ToListAsync());
        Assert.Equal((h.OwnChunk.Id, 0.9m), (evidence.DocumentChunkId, evidence.RelevanceScore));
        var rec = Assert.Single(await h.Db.AiRecommendations.ToListAsync());
        Assert.Null(rec.Confidence);
        Assert.Equal("fake:fake-1 investigation-v1", rec.ModelVersion);
        Assert.Contains(await h.Db.AuditLogs.ToListAsync(), a => a.Action == "InvestigationAnalyzed");
    }

    [Fact]
    public async Task Sources_from_another_organisation_are_dropped_with_the_statements_that_cite_them()
    {
        var h = await NewHost();
        var id = await OpenMismatch(h);
        h.Ai.Chunks.Add((h.OtherChunk.Id, h.OtherChunk.DocumentId)); // S2 belongs to the other organisation

        var a = (await h.Service.AnalyzeAsync(id, "Why?", default)).Analysis!;

        Assert.Equal(["S1"], a.Sources.Select(s => s.Id));
        Assert.Empty(a.Findings);
        Assert.Contains(a.Removed, r => r.Part == "finding" && r.Reason == "cites a source outside your organisation");
        Assert.DoesNotContain(await h.Db.InvestigationEvidence.ToListAsync(), e => e.DocumentChunkId == h.OtherChunk.Id);
        Assert.Equal("Why?", a.Question);
    }

    [Fact]
    public async Task An_analysis_about_other_transactions_is_refused_and_nothing_is_stored()
    {
        var h = await NewHost();
        var id = await OpenMismatch(h);
        h.Ai.Tweak = (_, a) => a with { Records = [.. a.Records, new AiRecord("R9", "candidate", "x", Guid.NewGuid())] };

        await Assert.ThrowsAsync<AiServiceUnavailableException>(() => h.Service.AnalyzeAsync(id, null, default));

        Assert.Empty(await h.Db.AiRecommendations.ToListAsync());
        Assert.Equal(InvestigationStatus.Open, (await h.Service.GetAsync(id, null, default))!.Status);
    }

    [Fact]
    public async Task Reanalysis_keeps_every_recommendation_and_replaces_evidence()
    {
        var h = await NewHost();
        var id = await OpenMismatch(h);
        await h.Service.AnalyzeAsync(id, null, default);
        await h.Service.AnalyzeAsync(id, "Is the candidate the same payment?", default);

        Assert.Equal(2, (await h.Service.GetAsync(id, null, default))!.AnalysisCount);
        Assert.Single(await h.Db.InvestigationEvidence.ToListAsync());
    }

    [Fact]
    public async Task Only_one_analysis_runs_at_a_time_and_resolved_or_unknown_investigations_are_refused()
    {
        var h = await NewHost();
        var id = await OpenMismatch(h);
        h.Ai.Gate = new TaskCompletionSource();
        var first = h.Service.AnalyzeAsync(id, null, default);
        while (h.Ai.Requests.Count == 0) await Task.Delay(10);

        Assert.Equal(AnalyzeOutcomeKind.Busy, (await h.Service.AnalyzeAsync(id, null, default)).Kind);
        h.Ai.Gate.SetResult();
        Assert.Equal(AnalyzeOutcomeKind.Completed, (await first).Kind);

        Assert.Equal(AnalyzeOutcomeKind.NotFound, (await h.Service.AnalyzeAsync(Guid.NewGuid(), null, default)).Kind);
        var inv = await h.Db.Investigations.FirstAsync(i => i.Id == id);
        inv.Status = InvestigationStatus.Resolved;
        await h.Db.SaveChangesAsync();
        Assert.Equal(AnalyzeOutcomeKind.Resolved, (await h.Service.AnalyzeAsync(id, null, default)).Kind);
    }
}
