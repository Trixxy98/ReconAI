using System.Text;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Imports;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Imports;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Tests.Imports;

/// <summary>Imports the real synthetic datasets and checks them against the Day 2 ground truth.</summary>
public class ImportServiceTests
{
    private static readonly string DatasetsDir = FindDatasets();

    private sealed record Ctx(AppDbContext Db, ImportService Service, Guid AccountId, Guid OtherAccountId);

    private static async Task<Ctx> Setup()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var org = new Organization { Name = "Demo" };
        var other = new Organization { Name = "Other" };
        var account = new BankAccount { OrganizationId = org.Id, Name = "Main", BankName = "X", AccountNumber = "111111", Currency = "MYR" };
        var otherAccount = new BankAccount { OrganizationId = other.Id, Name = "Other", BankName = "X", AccountNumber = "222222", Currency = "MYR" };
        seed.AddRange(org, other, account, otherAccount);
        await seed.SaveChangesAsync();

        var (db, user) = TestDb.Create(name);
        user.UserId = Guid.NewGuid();
        user.OrganizationId = org.Id;
        var service = new ImportService(db, [new CsvTableReader(), new XlsxTableReader()], new AuditLogger(db, user), user);
        return new Ctx(db, service, account.Id, otherAccount.Id);
    }

    private static ImportCommand File(Guid account, TransactionSource source, string relativePath) =>
        new(account, source, Path.GetFileName(relativePath), System.IO.File.OpenRead(Path.Combine(DatasetsDir, relativePath)), null);

    private static ImportCommand Csv(Guid account, string content, string name = "test.csv") =>
        new(account, TransactionSource.Bank, name, new MemoryStream(Encoding.UTF8.GetBytes(content)), null);

    [Fact]
    public async Task Synthetic_files_import_and_agree_with_ground_truth()
    {
        var ctx = await Setup();

        var bank = await ctx.Service.ImportAsync(File(ctx.AccountId, TransactionSource.Bank, "bank-statements/synthetic_bank_statement.csv"), default);
        var cashbook = await ctx.Service.ImportAsync(File(ctx.AccountId, TransactionSource.Cashbook, "cashbook/synthetic_cashbook.csv"), default);

        Assert.Equal(ImportOutcomeKind.Imported, bank.Kind);
        Assert.Equal(ImportOutcomeKind.Imported, cashbook.Kind);
        Assert.Equal(4990, bank.Summary!.RowCount);
        Assert.Equal(4902, cashbook.Summary!.RowCount);
        Assert.Equal("dd/MM/yyyy", bank.Summary.Mapping.DateFormat);
        Assert.Equal("Balance", bank.Summary.Mapping.Balance);

        // Bank file: closing balance in summary.json = opening + net movement.
        Assert.Equal(1_061_500.95m - 300_000.00m, bank.Summary.TotalMoneyIn - bank.Summary.TotalMoneyOut);

        // Every expected match must point at an imported bank row and cashbook row with the same amount.
        var bankByRow = await ctx.Db.BankTransactions.ToDictionaryAsync(t => t.SourceRowNumber!.Value);
        var cbByRow = await ctx.Db.CashbookTransactions.ToDictionaryAsync(t => t.SourceRowNumber!.Value);
        var lines = System.IO.File.ReadAllLines(Path.Combine(DatasetsDir, "ground-truth/expected_matches.csv")).Skip(1).ToList();
        Assert.Equal(4523, lines.Count);
        foreach (var line in lines)
        {
            var f = line.Split(',');
            var amount = decimal.Parse(f[4], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(amount, bankByRow[int.Parse(f[0])].Amount);
            foreach (var cbRow in f[1].Split('|'))
                Assert.Equal(amount, cbByRow[int.Parse(cbRow)].Amount);
        }

        Assert.All(cbByRow.Values, t => Assert.Matches(@"^(PV|OR)-\d{5}$", t.VoucherNo));
        Assert.Equal(2, await ctx.Db.ImportBatches.CountAsync());
        Assert.Contains(ctx.Db.AuditLogs.Local, a => a.Action == "Imported");
    }

    [Fact]
    public async Task Same_file_cannot_be_imported_twice()
    {
        var ctx = await Setup();
        const string content = "Date,Description,Amount\n13/10/2026,a,1.00\n";

        var first = await ctx.Service.ImportAsync(Csv(ctx.AccountId, content), default);
        var second = await ctx.Service.ImportAsync(Csv(ctx.AccountId, content, "renamed.csv"), default);

        Assert.Equal(ImportOutcomeKind.Imported, first.Kind);
        Assert.Equal(ImportOutcomeKind.AlreadyImported, second.Kind);
        Assert.Equal(first.Summary!.BatchId, second.ExistingBatchId);
        Assert.Equal(1, await ctx.Db.BankTransactions.CountAsync());
    }

    [Fact]
    public async Task Rejected_file_writes_no_transactions_but_is_audited()
    {
        var ctx = await Setup();

        var outcome = await ctx.Service.ImportAsync(Csv(ctx.AccountId, "Date,Description,Amount\n13/10/2026,a,abc\n13/10/2026,b,0\n"), default);

        Assert.Equal(ImportOutcomeKind.Rejected, outcome.Kind);
        Assert.Equal(2, outcome.TotalErrorCount);
        Assert.Equal(0, await ctx.Db.BankTransactions.CountAsync());
        Assert.Equal(0, await ctx.Db.ImportBatches.CountAsync());
        Assert.Contains(ctx.Db.AuditLogs.Local, a => a.Action == "ImportRejected");
    }

    [Fact]
    public async Task Another_tenants_account_is_not_found()
    {
        var ctx = await Setup();
        var outcome = await ctx.Service.ImportAsync(Csv(ctx.OtherAccountId, "Date,Description,Amount\n13/10/2026,a,1\n"), default);
        Assert.Equal(ImportOutcomeKind.BankAccountNotFound, outcome.Kind);
    }

    [Fact]
    public async Task Unsupported_extension_is_refused()
    {
        var ctx = await Setup();
        var outcome = await ctx.Service.ImportAsync(Csv(ctx.AccountId, "x", "statement.pdf"), default);
        Assert.Equal(ImportOutcomeKind.UnsupportedFile, outcome.Kind);
    }

    private static string FindDatasets()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "datasets", "ground-truth");
            if (Directory.Exists(candidate)) return Path.Combine(dir.FullName, "datasets");
        }
        throw new DirectoryNotFoundException("datasets/ground-truth not found. Run tools/datagen/datagen.py.");
    }
}
