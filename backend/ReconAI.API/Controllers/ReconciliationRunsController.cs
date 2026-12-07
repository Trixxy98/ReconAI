using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Reconciliation;
using ReconAI.Domain.Enums;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/reconciliation-runs")]
[Authorize(Policy = Policies.ReadRecords)]
public class ReconciliationRunsController(ReconciliationService runs) : ControllerBase
{
    public sealed record StartRunRequest([Required] Guid BankAccountId, [Required] DateOnly PeriodStart, [Required] DateOnly PeriodEnd);

    /// <summary>Runs the deterministic matching engine. Produces suggestions only; nothing is confirmed.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.OperateReconciliation)]
    public async Task<IActionResult> Start(StartRunRequest req, CancellationToken ct)
    {
        var outcome = await runs.StartAsync(new StartRunCommand(req.BankAccountId, req.PeriodStart, req.PeriodEnd), null, ct);
        return outcome.Kind switch
        {
            StartRunOutcomeKind.Completed => CreatedAtAction(nameof(Get), new { id = outcome.Summary!.Id }, outcome.Summary),
            StartRunOutcomeKind.BankAccountNotFound => NotFound(),
            StartRunOutcomeKind.InvalidPeriod => ValidationProblem(new ValidationProblemDetails(
                new Dictionary<string, string[]> { ["periodEnd"] = [outcome.Message!] })),
            StartRunOutcomeKind.NothingToReconcile => UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity, Title = outcome.Message,
            }),
            _ => throw new InvalidOperationException(outcome.Kind.ToString()),
        };
    }

    [HttpGet]
    public Task<IReadOnlyList<RunSummary>> List([FromQuery] Guid? bankAccountId, CancellationToken ct) =>
        runs.ListAsync(bankAccountId, ct);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RunSummary>> Get(Guid id, CancellationToken ct) =>
        await runs.SummaryAsync(id, ct) is { } s ? s : NotFound();

    [HttpGet("{id:guid}/matches")]
    public async Task<ActionResult<MatchPage>> Matches(Guid id, [FromQuery] MatchStatus? status, [FromQuery] MatchMethod? method,
        [FromQuery] bool? ambiguous, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        await runs.MatchesAsync(id, new MatchFilter(status, method, ambiguous, page, pageSize), ct) is { } p ? p : NotFound();

    /// <summary>Unmatched transactions with a deterministic explanation. Labels are a starting point for investigation.</summary>
    [HttpGet("{id:guid}/exceptions")]
    public async Task<ActionResult<ExceptionReport>> Exceptions(Guid id, [FromQuery] TransactionSource? side,
        [FromQuery] ExceptionType? type, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        await runs.ExceptionsAsync(id, new ExceptionFilter(side, type, page, pageSize), null, ct) is { } r ? r : NotFound();
}
