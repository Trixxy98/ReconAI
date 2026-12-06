using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Imports;
using ReconAI.Application.Transactions;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Imports;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Tests.Imports;

public class OverlapTests
{
    private static readonly string Datasets = FindDatasets();
    private static readonly string[] BankLines = File.ReadAllLines(Path.Combine(Datasets, "bank-statements/synthetic_bank_statement.csv"));

    private sealed record Host(AppDbContext Db, ImportService Imports, TransactionQueryService Queries, Guid AccountId, Guid OtherAccountId);

    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var org = new Organization { Name = "Demo" };
        var other = new Organization { Name = "Other" };
        var account = new BankAccount { OrganizationId = org.Id, Name = "Main", BankName = "X", AccountNumber = "111111", Currency = "MYR" };
        var otherAccount = new BankAccount { OrganizationId = other.Id, Name = "O", BankName = "X", AccountNumber = "222222", Currency = "MYR" };
        seed.AddRange(org, other, account, otherAccount);
        await seed.SaveChangesAsync();

        var (db, user) = TestDb.Create(name);
        user.UserId = Guid.NewGuid();
        user.OrganizationId = org.Id;
        return new Host(db, new ImportService(db, [new CsvTableReader()], new AuditLogger(db, user), user),
            new TransactionQueryService(db), account.Id, otherAccount.Id);
    }

    /// <summary>Bank statement data rows [first, last] (1-based) as a standalone CSV with header.</summary>
    private static ImportCommand Slice(Guid account, int first, int last, OverlapMode mode = OverlapMode.Reject)
    {
        var csv = string.Join('\n', BankLines.Take(1).Concat(BankLines.Skip(first).Take(last - first + 1))) + "\n";
        return new ImportCommand(account, TransactionSource.Bank, $"stmt_{first}_{last}.csv",
            new MemoryStream(Encoding.UTF8.GetBytes(csv)), new ColumnMapping { DateFormat = "dd/MM/yyyy" }, mode);
    }

    private static decimal NetOfRows(int first, int last) =>
        BankLines.Skip(first).Take(last - first + 1).Select(l => l.Split(','))
            .Sum(f => decimal.Parse(f[4] == "" ? "0" : f[4], CultureInfo.InvariantCulture)
                      - decimal.Parse(f[3] == "" ? "0" : f[3], CultureInfo.InvariantCulture));

    [Fact]
    public async Task Overlapping_statement_is_rejected_by_default_and_imports_only_new_rows_on_skip()
    {
        var h = await NewHost();
        Assert.Equal(ImportOutcomeKind.Imported, (await h.Imports.ImportAsync(Slice(h.AccountId, 1, 1000), default)).Kind);

        // Rows 801-1500: the first 200 are already in the account.
        var rejected = await h.Imports.ImportAsync(Slice(h.AccountId, 801, 1500), default);
        Assert.Equal(ImportOutcomeKind.Overlap, rejected.Kind);
        Assert.Equal(200, rejected.OverlapCount);
        Assert.Equal(500, rejected.NewRowCount);
        Assert.Equal(Enumerable.Range(1, 100), rejected.OverlappingRows!.Select(r => r.Row));
        Assert.Equal(1000, await h.Db.BankTransactions.CountAsync());

        var skipped = await h.Imports.ImportAsync(Slice(h.AccountId, 801, 1500, OverlapMode.Skip), default);
        Assert.Equal(ImportOutcomeKind.Imported, skipped.Kind);
        Assert.Equal(500, skipped.Summary!.RowCount);
        Assert.Equal(200, skipped.Summary.SkippedOverlapCount);
        Assert.Contains(skipped.Summary.Warnings, w => w.Code == "PERIOD_OVERLAP");

        // The account now holds rows 1-1500 exactly once: same count and same net movement as the source file.
        Assert.Equal(1500, await h.Db.BankTransactions.CountAsync());
        Assert.Equal(NetOfRows(1, 1500), await h.Db.BankTransactions.SumAsync(t => t.Amount));
        Assert.Equal(200, (await h.Db.ImportBatches.SingleAsync(b => b.FileName == "stmt_801_1500.csv")).SkippedRowCount);
    }

    [Fact]
    public async Task File_with_nothing_new_is_refused_even_in_skip_mode()
    {
        var h = await NewHost();
        await h.Imports.ImportAsync(Slice(h.AccountId, 1, 300), default);

        var outcome = await h.Imports.ImportAsync(Slice(h.AccountId, 101, 200, OverlapMode.Skip), default);

        Assert.Equal(ImportOutcomeKind.Overlap, outcome.Kind);
        Assert.Equal(100, outcome.OverlapCount);
        Assert.Contains("Nothing new", outcome.Message);
    }

    [Fact]
    public void Overlap_uses_multiset_counting()
    {
        var day = new DateOnly(2026, 10, 1);
        var existing = new[] { new OverlapDetector.ExistingRow(Guid.NewGuid(), day, -10m, "SERVICE CHG", null) };
        var parsed = new[]
        {
            new ParsedTransaction(1, day, -10m, "service  chg", null, null), // same, despite case and spacing
            new ParsedTransaction(2, day, -10m, "SERVICE CHG", null, null),  // a genuine second charge
            new ParsedTransaction(3, day, -10.01m, "SERVICE CHG", null, null),
        };

        var (fresh, overlaps) = OverlapDetector.Split(parsed, existing);

        Assert.Equal([1], overlaps.Select(o => o.Row));
        Assert.Equal([2, 3], fresh.Select(f => f.RowNumber));
    }

    [Fact]
    public async Task Duplicate_postings_in_cashbook_are_flagged_as_warnings()
    {
        var h = await NewHost();
        var outcome = await h.Imports.ImportAsync(new ImportCommand(h.AccountId, TransactionSource.Cashbook, "cashbook.csv",
            File.OpenRead(Path.Combine(Datasets, "cashbook/synthetic_cashbook.csv")), null), default);

        var flagged = outcome.Summary!.Warnings.Where(w => w.Code == "DUPLICATE_ROWS")
            .Select(w => string.Join('|', w.Rows)).ToHashSet();

        // Every duplicate_posting pair from ground truth must be among the warnings; it is still imported.
        var expected = File.ReadAllLines(Path.Combine(Datasets, "ground-truth/expected_matches.csv")).Skip(1)
            .Select(l => l.Split(',')).Where(f => f[3] == "duplicate_posting").Select(f => f[1]).ToList();
        Assert.Equal(68, expected.Count);
        Assert.All(expected, pair => Assert.Contains(pair, flagged));
        Assert.Equal(4902, outcome.Summary.RowCount);
    }

    [Fact]
    public async Task Transaction_query_pages_filters_and_totals_in_the_database()
    {
        var h = await NewHost();
        await h.Imports.ImportAsync(Slice(h.AccountId, 1, 400), default);

        var page2 = await h.Queries.QueryAsync(new TransactionQuery(h.AccountId, TransactionSource.Bank, Page: 2, PageSize: 50), default);
        Assert.Equal(400, page2.Total);
        Assert.Equal(50, page2.Items.Count);
        Assert.Equal(Enumerable.Range(51, 50), page2.Items.Select(i => i.SourceRowNumber!.Value));
        Assert.Equal(NetOfRows(1, 400), page2.TotalMoneyIn - page2.TotalMoneyOut); // totals span all pages

        var charges = await h.Queries.QueryAsync(new TransactionQuery(h.AccountId, TransactionSource.Bank, Search: "chg"), default);
        Assert.NotEmpty(charges.Items);
        Assert.All(charges.Items, i => Assert.Contains("CHG", i.Description));

        var july5 = new DateOnly(2026, 7, 5);
        var oneDay = await h.Queries.QueryAsync(new TransactionQuery(h.AccountId, TransactionSource.Bank, july5, july5), default);
        Assert.All(oneDay.Items, i => Assert.Equal(july5, i.Date));

        var huge = await h.Queries.QueryAsync(new TransactionQuery(h.AccountId, TransactionSource.Bank, PageSize: 10_000), default);
        Assert.Equal(TransactionQueryService.MaxPageSize, huge.PageSize);

        var foreign = await h.Queries.QueryAsync(new TransactionQuery(h.OtherAccountId, TransactionSource.Bank), default);
        Assert.Equal(0, foreign.Total);
    }

    private static string FindDatasets()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "datasets", "ground-truth")))
                return Path.Combine(dir.FullName, "datasets");
        throw new DirectoryNotFoundException("datasets/ground-truth not found.");
    }
}
