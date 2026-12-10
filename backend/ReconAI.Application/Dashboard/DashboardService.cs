using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Dashboard;

public sealed record ImportTotals(
    TransactionSource Source, int Files, int Rows, DateOnly? PeriodStart, DateOnly? PeriodEnd, DateTimeOffset? LastImportedAt);

/// <summary>
/// One bank account at a glance. Every number is computed by the backend from the database; the frontend
/// only formats. Reconciliation figures come from the latest completed run.
/// </summary>
public sealed record DashboardDto(
    Guid BankAccountId,
    IReadOnlyList<ImportTotals> Imports,
    RunSummary? LatestRun,
    /// <summary>Bank transactions in the run period that are suggested or confirmed, as a share of all of them.</summary>
    decimal? BankAccountedForRate,
    IReadOnlyList<ExceptionCount> Exceptions);

public sealed class DashboardService(IAppDbContext db, ReconciliationService runs)
{
    public async Task<DashboardDto?> GetAsync(Guid bankAccountId, CancellationToken ct)
    {
        if (!await db.BankAccounts.AnyAsync(a => a.Id == bankAccountId, ct)) return null;

        var imports = await db.ImportBatches
            .Where(b => b.BankAccountId == bankAccountId && b.Status == ImportStatus.Completed)
            .GroupBy(b => b.Source)
            .Select(g => new ImportTotals(g.Key, g.Count(), g.Sum(b => b.RowCount),
                g.Min(b => b.PeriodStart), g.Max(b => b.PeriodEnd), g.Max(b => (DateTimeOffset?)b.CreatedAt)))
            .ToListAsync(ct);

        var latestId = await db.ReconciliationRuns
            .Where(r => r.BankAccountId == bankAccountId && r.Status == ReconciliationRunStatus.Completed)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(ct);
        if (latestId is not { } id)
            return new DashboardDto(bankAccountId, imports.OrderBy(i => i.Source).ToList(), null, null, []);

        var run = (await runs.SummaryAsync(id, ct))!;
        var exceptions = (await runs.ExceptionsAsync(id, new ExceptionFilter(PageSize: 1), null, ct))!;
        decimal? rate = run.BankTransactions == 0
            ? null
            : Math.Round((run.BankTransactions - run.UnmatchedBank) / (decimal)run.BankTransactions, 4);

        return new DashboardDto(bankAccountId, imports.OrderBy(i => i.Source).ToList(), run, rate, exceptions.Counts);
    }
}
