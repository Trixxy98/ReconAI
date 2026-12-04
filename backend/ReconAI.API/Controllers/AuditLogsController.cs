using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/audit-logs")]
[Authorize(Policy = Policies.ReadRecords)]
public class AuditLogsController(IAppDbContext db) : ControllerBase
{
    public sealed record AuditLogDto(long Id, Guid? UserId, string EntityType, string? EntityId, string Action, string? Details, DateTimeOffset CreatedAt);

    [HttpGet]
    public async Task<IReadOnlyList<AuditLogDto>> List([FromQuery] int take = 100, CancellationToken ct = default) =>
        await db.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .Take(Math.Clamp(take, 1, 500))
            .Select(a => new AuditLogDto(a.Id, a.UserId, a.EntityType, a.EntityId, a.Action, a.Details, a.CreatedAt))
            .ToListAsync(ct);
}
