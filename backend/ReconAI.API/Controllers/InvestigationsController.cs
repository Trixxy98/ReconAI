using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Investigations;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/investigations")]
[Authorize(Policy = Policies.ReadRecords)]
public class InvestigationsController(InvestigationService investigations) : ControllerBase
{
    public sealed record OpenRequest([Required] Guid RunId, [Required] Guid BankTransactionId);

    /// <summary>Open (or return the existing) investigation for an unmatched bank transaction of a run.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.OperateReconciliation)]
    public async Task<IActionResult> Open(OpenRequest req, CancellationToken ct)
    {
        var outcome = await investigations.OpenAsync(new OpenInvestigationCommand(req.RunId, req.BankTransactionId), ct);
        return outcome.Kind switch
        {
            OpenInvestigationOutcomeKind.Created =>
                CreatedAtAction(nameof(Get), new { id = outcome.InvestigationId }, new { id = outcome.InvestigationId }),
            OpenInvestigationOutcomeKind.AlreadyOpen => Ok(new { id = outcome.InvestigationId }),
            OpenInvestigationOutcomeKind.RunNotFound => NotFound(),
            _ => UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity, Title = outcome.Message,
            }),
        };
    }

    [HttpGet]
    public Task<IReadOnlyList<InvestigationSummary>> List([FromQuery] Guid? runId, CancellationToken ct) =>
        investigations.ListAsync(runId, ct);

    /// <summary>Facts, exception and candidate cashbook records; every number comes from the database.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<InvestigationDetails>> Get(Guid id, CancellationToken ct) =>
        await investigations.GetAsync(id, null, ct) is { } d ? d : NotFound();
}
