using Microsoft.EntityFrameworkCore;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Tests;

public class TenantIsolationTests
{
    private static async Task<(Guid orgA, Guid orgB, string dbName)> SeedTwoTenants()
    {
        var name = Guid.NewGuid().ToString();
        var (db, _) = TestDb.Create(name);
        var a = new Organization { Name = "A" };
        var b = new Organization { Name = "B" };
        db.Organizations.AddRange(a, b);
        db.BankAccounts.AddRange(
            new BankAccount { OrganizationId = a.Id, Name = "A1", BankName = "X", AccountNumber = "111111", Currency = "MYR" },
            new BankAccount { OrganizationId = b.Id, Name = "B1", BankName = "X", AccountNumber = "222222", Currency = "MYR" });
        await db.SaveChangesAsync();
        return (a.Id, b.Id, name);
    }

    [Fact]
    public async Task Queries_only_return_the_callers_tenant()
    {
        var (orgA, _, name) = await SeedTwoTenants();
        var (db, user) = TestDb.Create(name);
        user.UserId = Guid.NewGuid();
        user.OrganizationId = orgA;

        var accounts = await db.BankAccounts.ToListAsync();

        Assert.Single(accounts);
        Assert.Equal("A1", accounts[0].Name);
        Assert.Single(await db.Organizations.ToListAsync());
    }

    [Fact]
    public async Task Unauthenticated_context_sees_no_tenant_data()
    {
        var (_, _, name) = await SeedTwoTenants();
        var (db, _) = TestDb.Create(name);

        Assert.Empty(await db.BankAccounts.ToListAsync());
        Assert.Empty(await db.Organizations.ToListAsync());
    }

    [Fact]
    public async Task New_rows_are_stamped_with_callers_tenant()
    {
        var (orgA, _, name) = await SeedTwoTenants();
        var (db, user) = TestDb.Create(name);
        user.UserId = Guid.NewGuid();
        user.OrganizationId = orgA;

        var acct = new BankAccount { Name = "A2", BankName = "X", AccountNumber = "333333", Currency = "MYR" };
        db.BankAccounts.Add(acct);
        await db.SaveChangesAsync();

        Assert.Equal(orgA, acct.OrganizationId);
    }

    [Fact]
    public async Task Writing_into_another_tenant_is_blocked()
    {
        var (orgA, orgB, name) = await SeedTwoTenants();
        var (db, user) = TestDb.Create(name);
        user.UserId = Guid.NewGuid();
        user.OrganizationId = orgA;

        db.BankAccounts.Add(new BankAccount { OrganizationId = orgB, Name = "evil", BankName = "X", AccountNumber = "444444", Currency = "MYR" });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Creating_tenant_data_without_context_fails()
    {
        var (db, _) = TestDb.Create(Guid.NewGuid().ToString());
        db.Users.Add(new User { Email = "x@y.test", FullName = "X", Role = UserRole.Auditor });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }
}
