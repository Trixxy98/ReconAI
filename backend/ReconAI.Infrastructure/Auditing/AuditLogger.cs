using System.Text.Json;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Infrastructure.Auditing;

public sealed class AuditLogger(AppDbContext db, ICurrentUser currentUser) : IAuditLogger
{
    public void Record(string entityType, string? entityId, string action, object? details = null,
        Guid? organizationId = null, Guid? userId = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            OrganizationId = organizationId ?? currentUser.OrganizationId,
            UserId = userId ?? currentUser.UserId,
            EntityType = entityType,
            EntityId = entityId,
            Action = action,
            Details = details is null ? null : JsonSerializer.Serialize(details),
            IpAddress = currentUser.IpAddress,
        });
    }
}
