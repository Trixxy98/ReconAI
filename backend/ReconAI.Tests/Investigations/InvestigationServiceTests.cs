using Microsoft.EntityFrameworkCore;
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
        AppDbContext Db, InvestigationService Service, ReconciliationService Runs, Guid RunId, Guid OrgId, Guid OtherOrgId, string Name);

    /// <summary>The synthetic dataset, reconciled for August 2026.</summary>
    private static async Task<Host> NewHost()
    {
        var name = Guid.NewGuid().ToString();
        var (seed, _) = TestDb.Create(name);
        var org = new Organization { Name = "Demo" };
        var other = new Organization { Name = "Other" };
        var user = new User { OrganizationId = org.Id, Email = "officer@demo.test", FullName = "Officer", PasswordHash = "x", Role = UserRole.FinanceOfficer };
        var account = new BankAccount { OrganizationId = org.Id, Name = "Main", BankName = "X", AccountNumber = "111111", Currency = "MYR" };
        seed.AddRange(org, other, user, account);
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
        return new Host(db, new InvestigationService(db, runs, audit, current), runs, run.Summary!.Id, org.Id, other.Id, name);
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
        var service = new InvestigationService(db, new ReconciliationService(db, audit, other), audit, other);

        Assert.Null(await service.GetAsync(id, null, default));
        Assert.Empty(await service.ListAsync(null, default));
        Assert.Equal(OpenInvestigationOutcomeKind.RunNotFound,
            (await service.OpenAsync(new OpenInvestigationCommand(h.RunId, ex.TransactionId), default)).Kind);
    }
}
