using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Infrastructure.Persistence;

/// <summary>
/// Development-only seed: two synthetic organizations so tenant isolation can be exercised from day one.
/// All data is fictional.
/// </summary>
public sealed class DevDataSeeder(AppDbContext db, IPasswordHasher hasher, ILogger<DevDataSeeder> logger)
{
    public async Task SeedAsync(string defaultPassword, CancellationToken ct = default)
    {
        if (await db.Organizations.IgnoreQueryFilters().AnyAsync(ct)) return;

        var demo = new Organization { Name = "Demo Trading Sdn Bhd (Synthetic)" };
        var other = new Organization { Name = "Other Holdings Bhd (Synthetic)" };
        db.Organizations.AddRange(demo, other);

        var hash = hasher.Hash(defaultPassword);
        User NewUser(Organization org, string email, string name, UserRole role) => new()
        {
            OrganizationId = org.Id, Email = email, FullName = name, Role = role, PasswordHash = hash,
        };

        db.Users.AddRange(
            NewUser(demo, "admin@demo.test", "Demo Admin", UserRole.Admin),
            NewUser(demo, "officer@demo.test", "Demo Finance Officer", UserRole.FinanceOfficer),
            NewUser(demo, "manager@demo.test", "Demo Finance Manager", UserRole.FinanceManager),
            NewUser(demo, "auditor@demo.test", "Demo Auditor", UserRole.Auditor),
            NewUser(other, "admin@other.test", "Other Admin", UserRole.Admin));

        db.BankAccounts.AddRange(
            new BankAccount { OrganizationId = demo.Id, Name = "Main Operating Account", BankName = "Synthetic Bank Berhad", AccountNumber = "1000-0000-0001", Currency = "MYR" },
            new BankAccount { OrganizationId = other.Id, Name = "Other Main Account", BankName = "Synthetic Bank Berhad", AccountNumber = "2000-0000-0001", Currency = "MYR" });

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seeded development organizations and users.");
    }
}
