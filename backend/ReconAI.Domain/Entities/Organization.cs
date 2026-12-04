using ReconAI.Domain.Enums;

namespace ReconAI.Domain.Entities;

public class Organization : Entity
{
    public required string Name { get; set; }
}

public class User : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public required string Email { get; set; }
    public required string FullName { get; set; }
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? LastLoginAt { get; set; }
}

public class BankAccount : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public required string Name { get; set; }
    public required string BankName { get; set; }
    public required string AccountNumber { get; set; }
    /// <summary>ISO 4217 code, e.g. MYR.</summary>
    public required string Currency { get; set; }
}
