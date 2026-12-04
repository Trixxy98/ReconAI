namespace ReconAI.Domain.Entities;

/// <summary>Every record that belongs to a tenant carries its organization id so isolation is enforced in queries.</summary>
public interface ITenantOwned
{
    Guid OrganizationId { get; set; }
}

public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
