using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Common;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record UserInfo(Guid Id, string Email, string FullName, UserRole Role, Guid OrganizationId, string OrganizationName);

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, UserInfo User);

public sealed class AuthService(IAppDbContext db, IPasswordHasher hasher, ITokenService tokens, IAuditLogger audit)
{
    public const string InvalidCredentials = "Invalid email or password.";

    public async Task<Result<LoginResponse>> LoginAsync(LoginRequest req, CancellationToken ct)
    {
        var email = NormalizeEmail(req.Email);

        // Login happens before a tenant is known, so tenant filters are bypassed deliberately here only.
        var user = await db.Users.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Email == email, ct);

        if (user is null || !user.IsActive || !hasher.Verify(user.PasswordHash, req.Password))
        {
            audit.Record("User", user?.Id.ToString(), "LoginFailed", new { email },
                organizationId: user?.OrganizationId, userId: user?.Id);
            await db.SaveChangesAsync(ct);
            return Result<LoginResponse>.Fail(InvalidCredentials);
        }

        var org = await db.Organizations.IgnoreQueryFilters().FirstAsync(o => o.Id == user.OrganizationId, ct);
        user.LastLoginAt = DateTimeOffset.UtcNow;
        audit.Record("User", user.Id.ToString(), "LoginSucceeded",
            organizationId: user.OrganizationId, userId: user.Id);
        await db.SaveChangesAsync(ct);

        var token = tokens.CreateToken(user);
        return Result<LoginResponse>.Ok(new LoginResponse(token.Token, token.ExpiresAt,
            new UserInfo(user.Id, user.Email, user.FullName, user.Role, org.Id, org.Name)));
    }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
}
