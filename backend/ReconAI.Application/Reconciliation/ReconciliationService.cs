using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Matching;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Reconciliation;

public sealed record StartRunCommand(Guid BankAccountId, DateOnly PeriodStart, DateOnly PeriodEnd);

public enum StartRunOutcomeKind { Completed, BankAccountNotFound, InvalidPeriod, NothingToReconcile }

public sealed record StartRunOutcome(StartRunOutcomeKind Kind, RunSummary? Summary = null, string? Message = null);

public sealed record RuleCount(MatchMethod Method, int Count);

/// <summary>
/// Run totals, always computed from the database at read time, so they reflect reviews done since the run.
/// "Unmatched" = in the period, not confirmed in any run, and not suggested in this run.
/// </summary>
public sealed record RunSummary(
    Guid Id, Guid BankAccountId, DateOnly PeriodStart, DateOnly PeriodEnd, ReconciliationRunStatus Status,
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, int EngineVersion,
    int BankTransactions, int CashbookTransactions,
    int Suggested, int Ambiguous, int Matched, int Rejected, int Superseded,
    int UnmatchedBank, int UnmatchedCashbook, decimal UnmatchedBankAmount, decimal UnmatchedCashbookAmount,
    IReadOnlyList<RuleCount> ByRule);

public sealed record MatchSide(Guid Id, int? SourceRowNumber, DateOnly Date, decimal Amount, string Description, string? Reference, string? VoucherNo);

public sealed record MatchDto(
    Guid Id, MatchStatus Status, MatchMethod Method, decimal Score, bool IsAmbiguous, int CompetingCandidates,
    MatchFeatures? Evidence, MatchSide Bank, MatchSide Cashbook);

public sealed record MatchPage(IReadOnlyList<MatchDto> Items, int Total, int Page, int PageSize);

public sealed record MatchFilter(MatchStatus? Status = null, MatchMethod? Method = null, bool? Ambiguous = null, int Page = 1, int PageSize = 50);

public sealed record ExceptionItem(
    TransactionSource Side, Guid TransactionId, int? SourceRowNumber, DateOnly Date, decimal Amount, string Description,
    string? Reference, string? VoucherNo, ExceptionType Type, string Reason,
    Guid? CounterpartId, int? CounterpartRowNumber, decimal? AmountDifference);

public sealed record ExceptionCount(TransactionSource Side, ExceptionType Type, int Count, decimal Amount);

/// <summary>Counts cover every exception in the run; Items is one page of the filtered list.</summary>
public sealed record ExceptionReport(
    IReadOnlyList<ExceptionCount> Counts, IReadOnlyList<ExceptionItem> Items, int Total, int Page, int PageSize);

public sealed record ExceptionFilter(TransactionSource? Side = null, ExceptionType? Type = null, int Page = 1, int PageSize = 50);

public sealed class ReconciliationService(IAppDbContext db, IAuditLogger audit, ICurrentUser currentUser)
{
    public const int MaxPeriodDays = 366;
    public const int MaxPageSize = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<StartRunOutcome> StartAsync(StartRunCommand cmd, MatchingOptions? options, CancellationToken ct)
    {
        var o = options ?? MatchingOptions.Default;
        if (cmd.PeriodEnd < cmd.PeriodStart)
            return new StartRunOutcome(StartRunOutcomeKind.InvalidPeriod, Message: "Period end is before period start.");
        if (cmd.PeriodEnd.DayNumber - cmd.PeriodStart.DayNumber + 1 > MaxPeriodDays)
            return new StartRunOutcome(StartRunOutcomeKind.InvalidPeriod, Message: $"A run covers at most {MaxPeriodDays} days.");

        var account = await db.BankAccounts.FirstOrDefaultAsync(a => a.Id == cmd.BankAccountId, ct);
        if (account is null) return new StartRunOutcome(StartRunOutcomeKind.BankAccountNotFound);

        var userId = currentUser.UserId ?? throw new InvalidOperationException("A run requires a signed-in user.");

        // Bank rows in the period. Cashbook rows may sit up to the tolerance outside it (a cheque written
        // on 29 June clears on 2 July), so the cashbook window is widened by the larger of the two windows.
        var widen = Math.Max(o.DateToleranceDays, o.ReferenceWindowDays);
        var bank = await Free(db.BankTransactions, account.Id, cmd.PeriodStart, cmd.PeriodEnd, ct);
        var cashbook = await Free(db.CashbookTransactions, account.Id,
            cmd.PeriodStart.AddDays(-widen), cmd.PeriodEnd.AddDays(widen), ct);
        if (bank.Count == 0 && cashbook.Count == 0)
            return new StartRunOutcome(StartRunOutcomeKind.NothingToReconcile,
                Message: "No unconfirmed bank or cashbook transactions in this period.");

        await SupersedeOverlappingRuns(account.Id, cmd, ct);

        var result = MatchingEngine.Match(bank, cashbook, o);

        var run = new ReconciliationRun
        {
            BankAccountId = account.Id,
            PeriodStart = cmd.PeriodStart,
            PeriodEnd = cmd.PeriodEnd,
            Status = ReconciliationRunStatus.Completed,
            CreatedByUserId = userId,
            CompletedAt = DateTimeOffset.UtcNow,
            EngineVersion = MatchingEngine.Version,
            EngineOptions = JsonSerializer.Serialize(o, Json),
        };
        db.ReconciliationRuns.Add(run);
        db.ReconciliationMatches.AddRange(result.Proposals.Select(p => new ReconciliationMatch
        {
            RunId = run.Id,
            BankTransactionId = p.BankTransactionId,
            CashbookTransactionId = p.CashbookTransactionId,
            Status = MatchStatus.Suggested,
            Method = (MatchMethod)(int)p.Rule,
            MatchScore = p.Score,
            IsAmbiguous = p.Ambiguous,
            CompetingCandidates = p.CompetingCandidates,
            Evidence = JsonSerializer.Serialize(p.Features, Json),
        }));

        audit.Record(nameof(ReconciliationRun), run.Id.ToString(), "ReconciliationRunCompleted", new
        {
            BankAccountId = account.Id, run.PeriodStart, run.PeriodEnd, run.EngineVersion,
            BankCandidates = bank.Count, CashbookCandidates = cashbook.Count,
            Suggested = result.Proposals.Count, Ambiguous = result.Proposals.Count(p => p.Ambiguous),
        });

        // One SaveChanges: the run, its suggestions, superseded older suggestions and the audit row commit together.
        await db.SaveChangesAsync(ct);
        return new StartRunOutcome(StartRunOutcomeKind.Completed, await SummaryAsync(run.Id, ct));
    }

    /// <summary>Transactions not already in a confirmed match. Confirmed pairs are never re-proposed.</summary>
    private async Task<List<MatchInput>> Free<T>(IQueryable<T> source, Guid accountId, DateOnly from, DateOnly to, CancellationToken ct)
        where T : TransactionRecord
    {
        var confirmed = db.ReconciliationMatches.Where(m => m.Status == MatchStatus.Matched);
        var isBank = typeof(T) == typeof(BankTransaction);
        return await source
            .Where(t => t.BankAccountId == accountId && t.TransactionDate >= from && t.TransactionDate <= to)
            .Where(t => isBank
                ? !confirmed.Any(m => m.BankTransactionId == t.Id)
                : !confirmed.Any(m => m.CashbookTransactionId == t.Id))
            .OrderBy(t => t.TransactionDate).ThenBy(t => t.SourceRowNumber).ThenBy(t => t.Id)
            .Select(t => new MatchInput(t.Id, t.TransactionDate, t.Amount, t.NormalizedDescription, t.NormalizedReference))
            .ToListAsync(ct);
    }

    private async Task SupersedeOverlappingRuns(Guid accountId, StartRunCommand cmd, CancellationToken ct)
    {
        var older = await db.ReconciliationRuns
            .Where(r => r.BankAccountId == accountId && r.Status == ReconciliationRunStatus.Completed
                        && r.PeriodStart <= cmd.PeriodEnd && r.PeriodEnd >= cmd.PeriodStart)
            .ToListAsync(ct);
        if (older.Count == 0) return;

        var ids = older.Select(r => r.Id).ToList();
        var open = await db.ReconciliationMatches
            .Where(m => ids.Contains(m.RunId) && m.Status == MatchStatus.Suggested)
            .ToListAsync(ct);
        foreach (var m in open) m.Status = MatchStatus.Superseded;
        foreach (var r in older)
        {
            r.Status = ReconciliationRunStatus.Superseded;
            audit.Record(nameof(ReconciliationRun), r.Id.ToString(), "ReconciliationRunSuperseded", new
            {
                SupersededSuggestions = open.Count(m => m.RunId == r.Id),
            });
        }
    }

    public async Task<RunSummary?> SummaryAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ReconciliationRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null) return null;

        var matches = db.ReconciliationMatches.Where(m => m.RunId == runId);
        var counts = await matches.GroupBy(m => new { m.Status, m.Method, m.IsAmbiguous })
            .Select(g => new { g.Key.Status, g.Key.Method, g.Key.IsAmbiguous, Count = g.Count() })
            .ToListAsync(ct);
        int Count(MatchStatus s) => counts.Where(c => c.Status == s).Sum(c => c.Count);

        // A transaction is accounted for if it is confirmed anywhere or still suggested in this run.
        var taken = db.ReconciliationMatches.Where(m =>
            m.Status == MatchStatus.Matched || (m.RunId == runId && m.Status == MatchStatus.Suggested));

        var bank = db.BankTransactions.Where(t => t.BankAccountId == run.BankAccountId
                                                  && t.TransactionDate >= run.PeriodStart && t.TransactionDate <= run.PeriodEnd);
        var cash = db.CashbookTransactions.Where(t => t.BankAccountId == run.BankAccountId
                                                      && t.TransactionDate >= run.PeriodStart && t.TransactionDate <= run.PeriodEnd);
        var unmatchedBank = bank.Where(t => !taken.Any(m => m.BankTransactionId == t.Id));
        var unmatchedCash = cash.Where(t => !taken.Any(m => m.CashbookTransactionId == t.Id));

        return new RunSummary(run.Id, run.BankAccountId, run.PeriodStart, run.PeriodEnd, run.Status,
            run.CreatedAt, run.CompletedAt, run.EngineVersion,
            await bank.CountAsync(ct), await cash.CountAsync(ct),
            Count(MatchStatus.Suggested),
            counts.Where(c => c.Status == MatchStatus.Suggested && c.IsAmbiguous).Sum(c => c.Count),
            Count(MatchStatus.Matched), Count(MatchStatus.Rejected), Count(MatchStatus.Superseded),
            await unmatchedBank.CountAsync(ct), await unmatchedCash.CountAsync(ct),
            await unmatchedBank.SumAsync(t => t.Amount, ct), await unmatchedCash.SumAsync(t => t.Amount, ct),
            counts.GroupBy(c => c.Method).OrderBy(g => g.Key).Select(g => new RuleCount(g.Key, g.Sum(c => c.Count))).ToList());
    }

    public async Task<IReadOnlyList<RunSummary>> ListAsync(Guid? bankAccountId, CancellationToken ct)
    {
        var ids = await db.ReconciliationRuns
            .Where(r => bankAccountId == null || r.BankAccountId == bankAccountId)
            .OrderByDescending(r => r.CreatedAt).Take(50).Select(r => r.Id).ToListAsync(ct);
        var list = new List<RunSummary>(ids.Count);
        foreach (var id in ids) list.Add((await SummaryAsync(id, ct))!);
        return list;
    }

    public async Task<MatchPage?> MatchesAsync(Guid runId, MatchFilter f, CancellationToken ct)
    {
        if (!await db.ReconciliationRuns.AnyAsync(r => r.Id == runId, ct)) return null;
        var page = Math.Max(1, f.Page);
        var size = Math.Clamp(f.PageSize, 1, MaxPageSize);

        var q = db.ReconciliationMatches.Where(m => m.RunId == runId);
        if (f.Status is { } s) q = q.Where(m => m.Status == s);
        if (f.Method is { } meth) q = q.Where(m => m.Method == meth);
        if (f.Ambiguous is { } amb) q = q.Where(m => m.IsAmbiguous == amb);

        var rows = await (
                from m in q
                join b in db.BankTransactions on m.BankTransactionId equals b.Id
                join c in db.CashbookTransactions on m.CashbookTransactionId equals c.Id
                orderby b.TransactionDate, b.SourceRowNumber
                select new { m, b, c })
            .Skip((page - 1) * size).Take(size)
            .ToListAsync(ct);

        var items = rows.Select(x => new MatchDto(x.m.Id, x.m.Status, x.m.Method, x.m.MatchScore, x.m.IsAmbiguous,
                x.m.CompetingCandidates,
                x.m.Evidence is null ? null : JsonSerializer.Deserialize<MatchFeatures>(x.m.Evidence, Json),
                new MatchSide(x.b.Id, x.b.SourceRowNumber, x.b.TransactionDate, x.b.Amount, x.b.Description, x.b.Reference, null),
                new MatchSide(x.c.Id, x.c.SourceRowNumber, x.c.TransactionDate, x.c.Amount, x.c.Description, x.c.Reference, x.c.VoucherNo)))
            .ToList();
        return new MatchPage(items, await q.CountAsync(ct), page, size);
    }

    /// <summary>
    /// Unmatched transactions of a run, each with a deterministic explanation. Computed at read time from the
    /// current state, so a pair confirmed or rejected after the run is reflected immediately.
    /// </summary>
    public async Task<ExceptionReport?> ExceptionsAsync(Guid runId, ExceptionFilter f, ExceptionOptions? options, CancellationToken ct)
    {
        var run = await db.ReconciliationRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null) return null;
        var items = await ClassifyAsync(run, options ?? ExceptionOptions.Default, ct);

        var counts = items.GroupBy(i => (i.Side, i.Type)).OrderBy(g => g.Key)
            .Select(g => new ExceptionCount(g.Key.Side, g.Key.Type, g.Count(), g.Sum(i => i.Amount)))
            .ToList();

        var filtered = items.Where(i => (f.Side == null || i.Side == f.Side) && (f.Type == null || i.Type == f.Type)).ToList();
        var page = Math.Max(1, f.Page);
        var size = Math.Clamp(f.PageSize, 1, MaxPageSize);
        return new ExceptionReport(counts, filtered.Skip((page - 1) * size).Take(size).ToList(), filtered.Count, page, size);
    }

    /// <summary>The exception for one transaction of a run, or null when it is matched, suggested or not in the run.</summary>
    public async Task<ExceptionItem?> ExceptionForAsync(ReconciliationRun run, Guid transactionId, CancellationToken ct) =>
        (await ClassifyAsync(run, ExceptionOptions.Default, ct)).FirstOrDefault(i => i.TransactionId == transactionId);

    private async Task<List<ExceptionItem>> ClassifyAsync(ReconciliationRun run, ExceptionOptions o, CancellationToken ct)
    {
        var runId = run.Id;

        // Counterparts and duplicate twins can sit just outside the period.
        var from = run.PeriodStart.AddDays(-o.CounterpartToleranceDays);
        var to = run.PeriodEnd.AddDays(o.CounterpartToleranceDays);
        var bank = await db.BankTransactions.AsNoTracking()
            .Where(t => t.BankAccountId == run.BankAccountId && t.TransactionDate >= from && t.TransactionDate <= to)
            .ToListAsync(ct);
        var cash = await db.CashbookTransactions.AsNoTracking()
            .Where(t => t.BankAccountId == run.BankAccountId && t.TransactionDate >= from && t.TransactionDate <= to)
            .ToListAsync(ct);

        var takenRows = await db.ReconciliationMatches
            .Where(m => m.Status == MatchStatus.Matched || (m.RunId == runId && m.Status == MatchStatus.Suggested))
            .Join(db.BankTransactions.Where(t => t.BankAccountId == run.BankAccountId),
                m => m.BankTransactionId, t => t.Id, (m, _) => new { m.BankTransactionId, m.CashbookTransactionId })
            .ToListAsync(ct);
        var taken = takenRows.SelectMany(m => new[] { m.BankTransactionId, m.CashbookTransactionId }).ToHashSet();

        ClassifierTx Tx(TransactionRecord t) => new(t.Id, t.TransactionDate, t.Amount, t.Description,
            t.NormalizedDescription, t.NormalizedReference, taken.Contains(t.Id));
        var classified = ExceptionClassifier.Classify(
            bank.Select(Tx).ToList(), cash.Select(Tx).ToList(), run.PeriodStart, run.PeriodEnd, o);

        var bankById = bank.ToDictionary(t => t.Id);
        var cashById = cash.ToDictionary(t => t.Id);
        TransactionRecord Find(Guid id) => bankById.TryGetValue(id, out var b) ? b : cashById[id];

        return classified.Select(c =>
            {
                var t = Find(c.TransactionId);
                var counterpartRow = c.CounterpartId is { } cid ? Find(cid).SourceRowNumber : null;
                return new ExceptionItem(c.Side, t.Id, t.SourceRowNumber, t.TransactionDate, t.Amount, t.Description,
                    t.Reference, (t as CashbookTransaction)?.VoucherNo, c.Type, c.Reason, c.CounterpartId, counterpartRow,
                    c.AmountDifference);
            })
            .OrderBy(i => i.Side).ThenBy(i => i.Date).ThenBy(i => i.SourceRowNumber)
            .ToList();
    }
}
