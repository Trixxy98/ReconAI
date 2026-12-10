using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Dashboard;
using ReconAI.Application.Imports;
using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Imports;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Tests.Reconciliation;

public class ReconciliationServiceTests
{
    private static readonly DateOnly Jul1 = new(2026, 7, 1);
    private static readonly DateOnly Dec31 = new(2026, 12, 31);

    private sealed record Host(AppDbContext Db, ReconciliationService Runs, Guid AccountId, Guid OtherAccountId, Guid UserId);

    /// <summary>A fresh tenant with the full synthetic dataset imported into one account.</summary>
    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var org = new Organization { Name = "Demo" };
        var other = new Organization { Name = "Other" };
        var user = new User { OrganizationId = org.Id, Email = "officer@demo.test", FullName = "Officer", PasswordHash = "x", Role = UserRole.FinanceOfficer };
        var account = new BankAccount { OrganizationId = org.Id, Name = "Main", BankName = "X", AccountNumber = "111111", Currency = "MYR" };
        var otherAccount = new BankAccount { OrganizationId = other.Id, Name = "O", BankName = "X", AccountNumber = "222222", Currency = "MYR" };
        seed.AddRange(org, other, user, account, otherAccount);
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
            Assert.Equal(ImportOutcomeKind.Imported, (await imports.ImportAsync(
                new ImportCommand(account.Id, source, path, File.OpenRead(Path.Combine(dir, path)), null), default)).Kind);

        return new Host(db, new ReconciliationService(db, audit, current), account.Id, otherAccount.Id, user.Id);
    }

    private static Task<StartRunOutcome> Run(Host h, DateOnly from, DateOnly to) =>
        h.Runs.StartAsync(new StartRunCommand(h.AccountId, from, to), null, default);

    [Fact]
    public async Task Full_period_run_stores_suggestions_that_agree_with_ground_truth()
    {
        var h = await NewHost();
        var outcome = await Run(h, Jul1, Dec31);

        Assert.Equal(StartRunOutcomeKind.Completed, outcome.Kind);
        var s = outcome.Summary!;
        Assert.Equal(4990, s.BankTransactions);
        Assert.Equal(4902, s.CashbookTransactions);
        // Every transaction is either suggested or unmatched; nothing is confirmed by the engine.
        Assert.Equal(s.BankTransactions, s.Suggested + s.UnmatchedBank);
        Assert.Equal(s.CashbookTransactions, s.Suggested + s.UnmatchedCashbook);
        Assert.Equal(0, s.Matched);
        Assert.Equal(s.Suggested, s.ByRule.Sum(r => r.Count));
        Assert.Equal(1, s.EngineVersion);

        // Stored suggestions, read back from the database, still score against ground truth.
        var data = await SyntheticDataset.LoadAsync();
        var expected = data.ExpectedMatches.ToDictionary(m => m.BankRow, m => m.CashbookRows);
        var stored = await (from m in h.Db.ReconciliationMatches
                            join b in h.Db.BankTransactions on m.BankTransactionId equals b.Id
                            join c in h.Db.CashbookTransactions on m.CashbookTransactionId equals c.Id
                            select new { Bank = b.SourceRowNumber!.Value, Cash = c.SourceRowNumber!.Value, m.Evidence }).ToListAsync();
        var correct = stored.Count(x => expected.TryGetValue(x.Bank, out var rows) && rows.Contains(x.Cash));
        Assert.True(correct / (double)stored.Count >= 0.999);
        Assert.All(stored, x => Assert.Contains("dateDiffDays", x.Evidence));

        var audit = await h.Db.AuditLogs.SingleAsync(a => a.Action == "ReconciliationRunCompleted");
        Assert.Equal(s.Id.ToString(), audit.EntityId);
    }

    [Fact]
    public async Task Rerun_supersedes_open_suggestions_and_never_reproposes_confirmed_pairs()
    {
        var h = await NewHost();
        var first = (await Run(h, Jul1, Dec31)).Summary!;

        // A manager confirms 100 suggestions (week 7 builds the endpoint; here we set the status directly).
        var confirmed = await h.Db.ReconciliationMatches.OrderBy(m => m.Id).Take(100).ToListAsync();
        foreach (var m in confirmed) m.Status = MatchStatus.Matched;
        await h.Db.SaveChangesAsync();

        var second = (await Run(h, Jul1, Dec31)).Summary!;

        var firstNow = (await h.Runs.SummaryAsync(first.Id, default))!;
        Assert.Equal(ReconciliationRunStatus.Superseded, firstNow.Status);
        Assert.Equal(100, firstNow.Matched);
        Assert.Equal(first.Suggested - 100, firstNow.Superseded);
        Assert.Equal(0, firstNow.Suggested);

        Assert.Equal(first.Suggested - 100, second.Suggested);
        var confirmedBank = confirmed.Select(m => m.BankTransactionId).ToHashSet();
        Assert.False(await h.Db.ReconciliationMatches.AnyAsync(m => m.RunId == second.Id && confirmedBank.Contains(m.BankTransactionId)));
        // Confirmed rows are accounted for, not counted as unmatched.
        Assert.Equal(first.UnmatchedBank, second.UnmatchedBank);
        Assert.Equal(1, await h.Db.AuditLogs.CountAsync(a => a.Action == "ReconciliationRunSuperseded"));
    }

    [Fact]
    public async Task Run_over_one_month_reaches_cashbook_entries_just_before_the_period()
    {
        var h = await NewHost();
        var sep1 = new DateOnly(2026, 9, 1);
        var s = (await Run(h, sep1, new DateOnly(2026, 9, 30))).Summary!;

        var crossing = await (from m in h.Db.ReconciliationMatches
                              join c in h.Db.CashbookTransactions on m.CashbookTransactionId equals c.Id
                              where m.RunId == s.Id && c.TransactionDate < sep1
                              select m).CountAsync();
        Assert.True(crossing > 0, "date-lag pairs that straddle the month start should still match");
        Assert.True(s.Suggested > 700);
    }

    [Fact]
    public async Task Invalid_requests_are_refused_without_side_effects()
    {
        var h = await NewHost();
        Assert.Equal(StartRunOutcomeKind.InvalidPeriod, (await Run(h, Dec31, Jul1)).Kind);
        Assert.Equal(StartRunOutcomeKind.InvalidPeriod, (await Run(h, Jul1, Jul1.AddDays(400))).Kind);
        Assert.Equal(StartRunOutcomeKind.NothingToReconcile, (await Run(h, new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 31))).Kind);
        Assert.Equal(StartRunOutcomeKind.BankAccountNotFound,
            (await h.Runs.StartAsync(new StartRunCommand(h.OtherAccountId, Jul1, Dec31), null, default)).Kind);
        Assert.Empty(await h.Db.ReconciliationRuns.ToListAsync());
    }

    [Fact]
    public async Task Matches_page_filters_and_carries_evidence()
    {
        var h = await NewHost();
        var s = (await Run(h, Jul1, Dec31)).Summary!;

        var ambiguous = (await h.Runs.MatchesAsync(s.Id, new MatchFilter(Ambiguous: true, PageSize: 500), default))!;
        Assert.Equal(s.Ambiguous, ambiguous.Total);
        Assert.All(ambiguous.Items, m => Assert.True(m.IsAmbiguous && m.CompetingCandidates > 0));

        var byRef = (await h.Runs.MatchesAsync(s.Id, new MatchFilter(Method: MatchMethod.ExactAmountExactReference, PageSize: 10), default))!;
        Assert.Equal(10, byRef.Items.Count);
        Assert.All(byRef.Items, m =>
        {
            Assert.True(m.Evidence!.ReferenceEqual);
            Assert.Equal(m.Bank.Amount, m.Cashbook.Amount);
            Assert.NotNull(m.Cashbook.VoucherNo);
        });

        Assert.Null(await h.Runs.MatchesAsync(Guid.NewGuid(), new MatchFilter(), default));
    }

    [Fact]
    public async Task Exceptions_explain_every_unmatched_transaction_and_follow_reviews()
    {
        var h = await NewHost();
        var s = (await Run(h, Jul1, Dec31)).Summary!;

        var report = (await h.Runs.ExceptionsAsync(s.Id, new ExceptionFilter(PageSize: 10), null, default))!;
        Assert.Equal(s.UnmatchedBank, report.Counts.Where(c => c.Side == TransactionSource.Bank).Sum(c => c.Count));
        Assert.Equal(s.UnmatchedCashbook, report.Counts.Where(c => c.Side == TransactionSource.Cashbook).Sum(c => c.Count));
        Assert.Equal(s.UnmatchedBankAmount, report.Counts.Where(c => c.Side == TransactionSource.Bank).Sum(c => c.Amount));
        Assert.Equal(211, report.Counts.Single(c => c.Type == ExceptionType.BankCharge).Count);
        Assert.Equal(s.UnmatchedBank + s.UnmatchedCashbook, report.Total);

        var mismatches = (await h.Runs.ExceptionsAsync(s.Id,
            new ExceptionFilter(TransactionSource.Bank, ExceptionType.AmountMismatch, PageSize: 200), null, default))!;
        Assert.Equal(101, mismatches.Total);
        Assert.All(mismatches.Items, i => Assert.NotNull(i.CounterpartRowNumber));

        // A manager rejects a suggested pair: both sides become exceptions on the next read.
        var rejected = await h.Db.ReconciliationMatches.FirstAsync(m => m.RunId == s.Id);
        rejected.Status = MatchStatus.Rejected;
        await h.Db.SaveChangesAsync();
        var after = (await h.Runs.ExceptionsAsync(s.Id, new ExceptionFilter(), null, default))!;
        Assert.Equal(report.Total + 2, after.Total);

        Assert.Null(await h.Runs.ExceptionsAsync(Guid.NewGuid(), new ExceptionFilter(), null, default));
    }

    [Fact]
    public async Task Dashboard_reports_imports_and_the_latest_completed_run()
    {
        var h = await NewHost();
        var dashboard = new DashboardService(h.Db, h.Runs);

        var before = (await dashboard.GetAsync(h.AccountId, default))!;
        Assert.Null(before.LatestRun);
        Assert.Equal([4990, 4902], before.Imports.Select(i => i.Rows));

        await Run(h, Jul1, Dec31);
        var latest = (await Run(h, Jul1, Dec31)).Summary!; // the first run is now superseded
        var d = (await dashboard.GetAsync(h.AccountId, default))!;

        Assert.Equal(latest.Id, d.LatestRun!.Id);
        Assert.Equal(Math.Round(4523m / 4990m, 4), d.BankAccountedForRate);
        Assert.Equal(latest.UnmatchedBank + latest.UnmatchedCashbook, d.Exceptions.Sum(e => e.Count));
        Assert.Null(await dashboard.GetAsync(h.OtherAccountId, default));
    }
}
