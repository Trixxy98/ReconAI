using Microsoft.EntityFrameworkCore;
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
    string? AiSummary, string? ResolutionNote, DateTimeOffset? ResolvedAt);

/// <summary>
/// Investigations of unmatched bank transactions (proposal §4 use case 1). Facts and candidates come from
/// the database and deterministic rules only; the AI analysis (week 6 day 2–3) explains them.
/// </summary>
public sealed class InvestigationService(
    IAppDbContext db, ReconciliationService reconciliation, IAuditLogger audit, ICurrentUser currentUser)
{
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
            candidates, inv.AiSummary, inv.ResolutionNote, inv.ResolvedAt);
    }

    private static CandidateInput Input(TransactionRecord t) =>
        new(t.Id, t.TransactionDate, t.Amount, t.Description, t.NormalizedDescription, t.NormalizedReference);

    private static TransactionFacts Facts(TransactionRecord t) =>
        new(t.Id, t.SourceRowNumber, t.TransactionDate, t.Amount, t.Description, t.Reference, (t as CashbookTransaction)?.VoucherNo);
}
