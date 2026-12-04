using Microsoft.AspNetCore.Identity;
using ReconAI.Application.Abstractions;

namespace ReconAI.Infrastructure.Security;

/// <summary>Wraps ASP.NET Core Identity's PBKDF2 hasher rather than rolling our own crypto.</summary>
public sealed class IdentityPasswordHasher : IPasswordHasher
{
    private static readonly object Subject = new();
    private readonly PasswordHasher<object> _inner = new();

    public string Hash(string password) => _inner.HashPassword(Subject, password);

    public bool Verify(string hash, string password) =>
        !string.IsNullOrEmpty(hash) &&
        _inner.VerifyHashedPassword(Subject, hash, password) != PasswordVerificationResult.Failed;
}
