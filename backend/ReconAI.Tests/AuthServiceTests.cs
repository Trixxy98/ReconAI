using Microsoft.Extensions.Options;
using ReconAI.API.Contracts;
using ReconAI.Application.Auth;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Security;

namespace ReconAI.Tests;

public class AuthServiceTests
{
    private const string Password = "Correct-Horse-Battery-1";

    private static async Task<(AuthService svc, Infrastructure.Persistence.AppDbContext db)> Setup(bool active = true)
    {
        var name = Guid.NewGuid().ToString();
        var (seedDb, _) = TestDb.Create(name);
        var hasher = new IdentityPasswordHasher();
        var org = new Organization { Name = "Org" };
        seedDb.Organizations.Add(org);
        seedDb.Users.Add(new User
        {
            OrganizationId = org.Id, Email = "officer@demo.test", FullName = "Officer",
            Role = UserRole.FinanceOfficer, PasswordHash = hasher.Hash(Password), IsActive = active,
        });
        await seedDb.SaveChangesAsync();

        var (db, user) = TestDb.Create(name);
        var tokens = new JwtTokenService(Options.Create(new JwtOptions { SigningKey = new string('k', 40) }));
        return (new AuthService(db, hasher, tokens, new AuditLogger(db, user)), db);
    }

    [Fact]
    public async Task Valid_credentials_return_token_and_audit_entry()
    {
        var (svc, db) = await Setup();

        var result = await svc.LoginAsync(new LoginRequest("  Officer@Demo.TEST ", Password), default);

        Assert.True(result.IsSuccess);
        Assert.False(string.IsNullOrEmpty(result.Value!.AccessToken));
        Assert.Equal(UserRole.FinanceOfficer, result.Value.User.Role);
        Assert.Contains(db.AuditLogs.Local, a => a.Action == "LoginSucceeded");
    }

    [Theory]
    [InlineData("officer@demo.test", "wrong-password")]
    [InlineData("nobody@demo.test", Password)]
    public async Task Invalid_credentials_fail_with_generic_message(string email, string password)
    {
        var (svc, db) = await Setup();

        var result = await svc.LoginAsync(new LoginRequest(email, password), default);

        Assert.False(result.IsSuccess);
        Assert.Equal(AuthService.InvalidCredentials, result.Error);
        Assert.Contains(db.AuditLogs.Local, a => a.Action == "LoginFailed");
    }

    [Fact]
    public async Task Inactive_user_cannot_log_in()
    {
        var (svc, _) = await Setup(active: false);
        var result = await svc.LoginAsync(new LoginRequest("officer@demo.test", Password), default);
        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData("1000-0000-0001", "••••••••••0001")]
    [InlineData("123", "•••")]
    public void Account_numbers_are_masked(string input, string expected) =>
        Assert.Equal(expected, Masking.MaskAccountNumber(input));
}
