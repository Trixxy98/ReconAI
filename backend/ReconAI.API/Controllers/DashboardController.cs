using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Dashboard;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/dashboard")]
[Authorize(Policy = Policies.ReadRecords)]
public class DashboardController(DashboardService dashboard) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<DashboardDto>> Get([FromQuery] Guid bankAccountId, CancellationToken ct) =>
        await dashboard.GetAsync(bankAccountId, ct) is { } d ? d : NotFound();
}
