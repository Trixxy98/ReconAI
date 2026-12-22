using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;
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

    public sealed record AnalyzeRequest([MaxLength(InvestigationService.MaxQuestionLength)] string? Question);

    /// <summary>
    /// AI analysis of the investigation from database facts and retrieved evidence. Advice only: it confirms
    /// no match and posts nothing. Can take a minute with a local model.
    /// </summary>
    [HttpPost("{id:guid}/analyze")]
    [Authorize(Policy = Policies.OperateReconciliation)]
    public async Task<ActionResult<InvestigationAnalysisDto>> Analyze(Guid id, AnalyzeRequest? req, CancellationToken ct)
    {
        try
        {
            // Not tied to the request: if the user leaves or a proxy gives up, the analysis still finishes and is
            // stored (it can take minutes with a local model). The AI client's own timeout bounds it.
            var outcome = await investigations.AnalyzeAsync(id, req?.Question, CancellationToken.None);
            return outcome.Kind switch
            {
                AnalyzeOutcomeKind.Completed => outcome.Analysis!,
                AnalyzeOutcomeKind.NotFound => NotFound(),
                AnalyzeOutcomeKind.Resolved => Conflict(new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict, Title = "The investigation is resolved.",
                }),
                AnalyzeOutcomeKind.Busy => Conflict(new ProblemDetails
                {
                    Status = StatusCodes.Status409Conflict, Title = "An analysis of this investigation is already running.",
                }),
                _ => throw new InvalidOperationException(outcome.Kind.ToString()),
            };
        }
        catch (AiServiceUnavailableException e)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The AI analysis is not available right now.",
                detail: e.Message);
        }
    }

    [HttpGet]
    public Task<IReadOnlyList<InvestigationSummary>> List([FromQuery] Guid? runId, CancellationToken ct) =>
        investigations.ListAsync(runId, ct);

    /// <summary>Facts, exception and candidate cashbook records; every number comes from the database.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<InvestigationDetails>> Get(Guid id, CancellationToken ct) =>
        await investigations.GetAsync(id, null, ct) is { } d ? d : NotFound();
}
