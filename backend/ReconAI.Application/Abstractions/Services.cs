using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Abstractions;

/// <summary>Identity of the caller, derived only from validated JWT claims — never from request bodies.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    Guid? OrganizationId { get; }
    UserRole? Role { get; }
    string? IpAddress { get; }
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string hash, string password);
}

public interface ITokenService
{
    AccessToken CreateToken(User user);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

public interface IAuditLogger
{
    /// <summary>Stages an audit entry on the current unit of work; it is committed with the caller's SaveChanges.</summary>
    void Record(string entityType, string? entityId, string action, object? details = null,
        Guid? organizationId = null, Guid? userId = null);
}
