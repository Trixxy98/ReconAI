using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Investigations;

public sealed record OpenInvestigationCommand(Guid RunId, Guid BankTransactionId);

public enum OpenInvestigationOutcomeKind { Created, AlreadyOpen, RunNotFound, RunNotCompleted, NotAnException }

public sealed record OpenInvestigationOutcome(OpenInvestigationOutcomeKind Kind, Guid? InvestigationId = null, string? Message = null);

public sealed record TransactionFacts(
    Guid Id, int? SourceRowNumber, DateOnly Date, decimal Amount, string Description, string? Reference, string? VoucherNo);

public sealed record ExceptionFacts(
    ExceptionType Type, string Reason, Guid? CounterpartId, int? CounterpartRowNumber, decimal? AmountDifference);

public sealed record CandidateDto(TransactionFacts Record, CandidateFacts Facts);

public sealed record InvestigationSummary(
    Guid Id, Guid RunId, Guid BankTransactionId, DateOnly Date, decimal Amount, string Description,
    InvestigationStatus Status, DateTimeOffset CreatedAt);

public sealed record InvestigationDetails(
    Guid Id, Guid RunId, InvestigationStatus Status, DateTimeOffset CreatedAt, Guid CreatedByUserId,
    TransactionFacts BankTransaction, ExceptionFacts? Exception, IReadOnlyList<CandidateDto> Candidates,
    string? AiSummary, string? ResolutionNote, DateTimeOffset? ResolvedAt,
    InvestigationAnalysisDto? LatestAnalysis = null, int AnalysisCount = 0);

public sealed record AnalysisSourceDto(
    string Id, Guid DocumentId, Guid ChunkId, string FileName, string DocumentType, int? PageNumber, string? SectionTitle,
    string Text, string Citation, double? Relevance, bool Cited);

/// <summary>An AI analysis after the AI service's and the backend's checks. Stored whole in ai_recommendations.</summary>
public sealed record InvestigationAnalysisDto(
    Guid RecommendationId, string Status, AiStatement? Summary, IReadOnlyList<AiStatement> Findings,
    IReadOnlyList<AiCandidateAssessment> CandidateAssessments, IReadOnlyList<AiStatement> Conflicts,
    IReadOnlyList<string> Limitations, string SuggestedAction, AiStatement? ActionReason, IReadOnlyList<AiRemoved> Removed,
    IReadOnlyList<string> Notes, IReadOnlyList<AiRecord> Records, IReadOnlyList<AnalysisSourceDto> Sources,
    string Provider, string? Model, string PromptVersion, string? Question, DateTimeOffset AnalyzedAt, Guid AnalyzedByUserId,
    bool RequiresHumanApproval = true);

public enum AnalyzeOutcomeKind { Completed, NotFound, Resolved, Busy }

public sealed record AnalyzeOutcome(AnalyzeOutcomeKind Kind, InvestigationAnalysisDto? Analysis = null);

/// <summary>
/// Investigations of unmatched bank transactions (proposal §4 use case 1). Facts and candidates come from
/// the database and deterministic rules only; the AI analysis (week 6 day 2–3) explains them.
/// </summary>
public sealed class InvestigationService(
    IAppDbContext db, ReconciliationService reconciliation, IAuditLogger audit, ICurrentUser currentUser,
    IAiInvestigationClient ai, ILogger<InvestigationService> logger)
{
    public const int MaxQuestionLength = 1000;
    private static readonly ConcurrentDictionary<Guid, byte> Running = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<OpenInvestigationOutcome> OpenAsync(OpenInvestigationCommand cmd, CancellationToken ct)
    {
        var run = await db.ReconciliationRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == cmd.RunId, ct);
        if (run is null) return new(OpenInvestigationOutcomeKind.RunNotFound);
        if (run.Status != ReconciliationRunStatus.Completed)
            return new(OpenInvestigationOutcomeKind.RunNotCompleted, Message: $"The run is {run.Status}.");

        var existing = await db.Investigations.AsNoTracking()
            .FirstOrDefaultAsync(i => i.RunId == run.Id && i.BankTransactionId == cmd.BankTransactionId, ct);
        if (existing is not null) return new(OpenInvestigationOutcomeKind.AlreadyOpen, existing.Id);

        var exception = await reconciliation.ExceptionForAsync(run, cmd.BankTransactionId, ct);
        if (exception is null || exception.Side != TransactionSource.Bank)
            return new(OpenInvestigationOutcomeKind.NotAnException,
                Message: "Only an unmatched bank transaction of this run can be investigated.");

        var userId = currentUser.UserId ?? throw new InvalidOperationException("Opening an investigation requires a user.");
        var investigation = new Investigation
        {
            OrganizationId = run.OrganizationId, RunId = run.Id, BankTransactionId = cmd.BankTransactionId,
            Status = InvestigationStatus.Open, CreatedByUserId = userId,
        };
        db.Investigations.Add(investigation);
        audit.Record(nameof(Investigation), investigation.Id.ToString(), "InvestigationOpened", new
        {
            RunId = run.Id, cmd.BankTransactionId, exception.Type, exception.Amount,
        });
        await db.SaveChangesAsync(ct);
        return new(OpenInvestigationOutcomeKind.Created, investigation.Id);
    }

    public async Task<IReadOnlyList<InvestigationSummary>> ListAsync(Guid? runId, CancellationToken ct) =>
        // Order and limit before projecting into the record: Npgsql cannot order by a constructor argument.
        await db.Investigations.AsNoTracking()
            .Where(i => runId == null || i.RunId == runId)
            .OrderByDescending(i => i.CreatedAt)
            .Take(500)
            .Join(db.BankTransactions, i => i.BankTransactionId, t => t.Id, (i, t) => new InvestigationSummary(
                i.Id, i.RunId, t.Id, t.TransactionDate, t.Amount, t.Description, i.Status, i.CreatedAt))
            .ToListAsync(ct);

    public async Task<InvestigationDetails?> GetAsync(Guid id, CandidateOptions? options, CancellationToken ct)
    {
        var o = options ?? CandidateOptions.Default;
        var inv = await db.Investigations.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (inv is null) return null;
        var run = await db.ReconciliationRuns.AsNoTracking().FirstAsync(r => r.Id == inv.RunId, ct);
        var bank = await db.BankTransactions.AsNoTracking().FirstAsync(t => t.Id == inv.BankTransactionId, ct);

        // The exception can change after opening (e.g. a later approval); null then means "no longer unmatched".
        var exception = await reconciliation.ExceptionForAsync(run, bank.Id, ct);

        var from = bank.TransactionDate.AddDays(-o.WindowDays);
        var to = bank.TransactionDate.AddDays(o.WindowDays);
        var taken = db.ReconciliationMatches
            .Where(m => m.Status == MatchStatus.Matched || (m.RunId == run.Id && m.Status == MatchStatus.Suggested))
            .Select(m => m.CashbookTransactionId);
        var pool = await db.CashbookTransactions.AsNoTracking()
            .Where(c => c.BankAccountId == bank.BankAccountId && c.TransactionDate >= from && c.TransactionDate <= to)
            .Where(c => !taken.Contains(c.Id))
            .ToListAsync(ct);

        var byId = pool.ToDictionary(c => c.Id);
        var candidates = CandidateFinder.Find(Input(bank), pool.Select(Input), o)
            .Select(f => new CandidateDto(Facts(byId[f.CashbookTransactionId]), f))
            .ToList();

        return new InvestigationDetails(
            inv.Id, inv.RunId, inv.Status, inv.CreatedAt, inv.CreatedByUserId, Facts(bank),
            exception is null ? null : new ExceptionFacts(exception.Type, exception.Reason, exception.CounterpartId,
                exception.CounterpartRowNumber, exception.AmountDifference),
            candidates, inv.AiSummary, inv.ResolutionNote, inv.ResolvedAt,
            await LatestAnalysisAsync(inv.Id, ct),
            await db.AiRecommendations.CountAsync(r => r.InvestigationId == inv.Id, ct));
    }

    private async Task<InvestigationAnalysisDto?> LatestAnalysisAsync(Guid investigationId, CancellationToken ct)
    {
        var raw = await db.AiRecommendations.AsNoTracking()
            .Where(r => r.InvestigationId == investigationId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => r.RawResponse)
            .FirstOrDefaultAsync(ct);
        return raw is null ? null : JsonSerializer.Deserialize<InvestigationAnalysisDto>(raw, Json);
    }

    /// <summary>
    /// Ask the AI service to explain the investigation from the current facts, check the result again here,
    /// and store it. The analysis is advice for a person; it changes no match and no balance.
    /// One analysis per investigation at a time (single backend instance).
    /// </summary>
    public async Task<AnalyzeOutcome> AnalyzeAsync(Guid id, string? question, CancellationToken ct)
    {
        question = string.IsNullOrWhiteSpace(question) ? null : question.Trim();
        if (question is { Length: > MaxQuestionLength })
            throw new ArgumentException($"Keep the question under {MaxQuestionLength} characters.", nameof(question));

        var details = await GetAsync(id, null, ct);
        if (details is null) return new(AnalyzeOutcomeKind.NotFound);
        if (details.Status == InvestigationStatus.Resolved) return new(AnalyzeOutcomeKind.Resolved);
        if (!Running.TryAdd(id, 0)) return new(AnalyzeOutcomeKind.Busy);
        try
        {
            var orgId = currentUser.OrganizationId ?? throw new InvalidOperationException("Analysis requires an organisation.");
            var userId = currentUser.UserId ?? throw new InvalidOperationException("Analysis requires a user.");
            var e = details.Exception;
            var request = new AiAnalyzeRequest(id, question, Tx(details.BankTransaction),
                e is null ? null : new AiExceptionIn(e.Type.ToString(), e.Reason, e.AmountDifference),
                details.Candidates.Select(c => new AiCandidateIn(Tx(c.Record), c.Facts.AmountDifference,
                    c.Facts.DateDifferenceDays, c.Facts.Signals)).ToList());

            var result = await ai.AnalyzeAsync(orgId, request, ct);
            var analysis = await CheckAsync(result, details, question, userId, ct);

            var inv = await db.Investigations.FirstAsync(i => i.Id == id, ct);
            var old = await db.InvestigationEvidence.Where(x => x.InvestigationId == id).ToListAsync(ct);
            db.InvestigationEvidence.RemoveRange(old); // evidence reflects the latest analysis; every analysis stays in ai_recommendations
            foreach (var s in analysis.Sources)
                db.InvestigationEvidence.Add(new InvestigationEvidence
                {
                    OrganizationId = inv.OrganizationId, InvestigationId = id, DocumentChunkId = s.ChunkId,
                    RelevanceScore = Math.Round((decimal)Math.Clamp(s.Relevance ?? 0, 0, 1), 4),
                });
            db.AiRecommendations.Add(new AiRecommendation
            {
                Id = analysis.RecommendationId, OrganizationId = inv.OrganizationId, InvestigationId = id,
                Recommendation = analysis.SuggestedAction, Confidence = null,
                ModelVersion = Truncate($"{result.Provider}:{result.Model} {result.PromptVersion}", 100),
                RawResponse = JsonSerializer.Serialize(analysis, Json),
            });
            inv.AiSummary = analysis.Summary?.Statement;
            if (inv.Status == InvestigationStatus.Open) inv.Status = InvestigationStatus.Investigating;

            audit.Record(nameof(Investigation), id.ToString(), "InvestigationAnalyzed", new
            {
                analysis.RecommendationId, analysis.Status, analysis.SuggestedAction, result.Provider, result.Model,
                result.PromptVersion, Question = question, Findings = analysis.Findings.Count, Removed = analysis.Removed.Count,
                CitedDocuments = analysis.Sources.Where(s => s.Cited).Select(s => s.DocumentId).Distinct(),
                result.InputTokens, result.OutputTokens, result.LatencyMs,
            });
            await db.SaveChangesAsync(ct);
            return new(AnalyzeOutcomeKind.Completed, analysis);
        }
        finally
        {
            Running.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Backend-side checks on top of the AI service's own: every document source must be a Ready document of
    /// this organisation, and every record must be one of the transactions we sent. Statements citing a
    /// source that fails are removed.
    /// </summary>
    private async Task<InvestigationAnalysisDto> CheckAsync(
        AiAnalysis r, InvestigationDetails details, string? question, Guid userId, CancellationToken ct)
    {
        var sent = details.Candidates.Select(c => c.Record.Id).Append(details.BankTransaction.Id).ToHashSet();
        if (r.InvestigationId != details.Id || r.Records.Any(x => x.TransactionId is { } t && !sent.Contains(t)))
            throw new AiServiceUnavailableException("The AI service returned an analysis that does not match this investigation.");

        var chunkIds = r.Sources.Select(s => s.ChunkId).ToList();
        var allowed = await db.DocumentChunks.AsNoTracking()
            .Where(c => chunkIds.Contains(c.Id))
            .Join(db.Documents.Where(d => d.Status == DocumentStatus.Ready), c => c.DocumentId, d => d.Id,
                (c, d) => new { ChunkId = c.Id, DocumentId = d.Id, d.DocumentType })
            .ToListAsync(ct);
        var allowedByChunk = allowed.ToDictionary(a => a.ChunkId);
        var bad = r.Sources.Where(s => !allowedByChunk.TryGetValue(s.ChunkId, out var a) || a.DocumentId != s.DocumentId)
            .Select(s => s.Id).ToHashSet();
        if (bad.Count > 0)
            logger.LogWarning("Removed {Count} analysis source(s) outside organisation or not ready for investigation {Id}",
                bad.Count, details.Id);

        var removed = r.Removed.ToList();
        List<T> Keep<T>(IEnumerable<T> items, string part, Func<T, AiStatement> statement) =>
            items.Where(x =>
            {
                var st = statement(x);
                if (!st.SourceIds.Any(bad.Contains)) return true;
                removed.Add(new AiRemoved(part, st.Statement, st.SourceIds, "cites a source outside your organisation"));
                return false;
            }).ToList();

        var summary = r.Summary is null ? null : Keep([r.Summary], "summary", x => x).FirstOrDefault();
        var findings = Keep(r.Findings, "finding", x => x);
        var conflicts = Keep(r.Conflicts, "conflict", x => x);
        var actionReason = r.ActionReason is null ? null : Keep([r.ActionReason], "action_reason", x => x).FirstOrDefault();
        var candidateIds = details.Candidates.Select(c => c.Record.Id).ToHashSet();
        var assessments = Keep(r.CandidateAssessments.Where(a => candidateIds.Contains(a.CashbookTransactionId)),
            "candidate_assessment", a => new AiStatement(a.Statement, a.SourceIds));

        var notes = r.Notes.ToList();
        var status = r.Status;
        if (status == "analysis_completed" && summary is null && findings.Count == 0)
        {
            status = "insufficient_evidence";
            notes.Add("Nothing in the analysis passed the evidence checks.");
        }

        var cited = summary is null ? new HashSet<string>() : summary.SourceIds.ToHashSet();
        foreach (var st in findings.Concat(conflicts).Concat(actionReason is null ? [] : [actionReason])) cited.UnionWith(st.SourceIds);
        foreach (var a in assessments) cited.UnionWith(a.SourceIds);

        var sources = r.Sources.Where(s => !bad.Contains(s.Id)).Select(s => new AnalysisSourceDto(
            s.Id, s.DocumentId, s.ChunkId, s.FileName, allowedByChunk[s.ChunkId].DocumentType.ToString(), s.PageNumber,
            s.SectionTitle, s.Text, s.Citation, s.Relevance, cited.Contains(s.Id))).ToList();

        return new InvestigationAnalysisDto(Guid.CreateVersion7(), status, summary, findings, assessments, conflicts,
            r.Limitations, r.SuggestedAction, actionReason, removed, notes, r.Records, sources, r.Provider, r.Model,
            r.PromptVersion, question, DateTimeOffset.UtcNow, userId);
    }

    private static AiTxIn Tx(TransactionFacts t) => new(t.Id, t.Date, t.Amount, t.Description, t.Reference, t.VoucherNo);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private static CandidateInput Input(TransactionRecord t) =>
        new(t.Id, t.TransactionDate, t.Amount, t.Description, t.NormalizedDescription, t.NormalizedReference);

    private static TransactionFacts Facts(TransactionRecord t) =>
        new(t.Id, t.SourceRowNumber, t.TransactionDate, t.Amount, t.Description, t.Reference, (t as CashbookTransaction)?.VoucherNo);
}
