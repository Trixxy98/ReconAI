using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Answers;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/answers")]
[Authorize(Policy = Policies.ReadRecords)]
public class AnswersController(PolicyAnswerService answers) : ControllerBase
{
    /// <summary>Ask about policies or past cases. The answer explains documents; it never decides anything.</summary>
    [HttpPost("policy")]
    public async Task<ActionResult<PolicyAnswerDto>> Policy([FromBody] PolicyQuestionRequest request, CancellationToken ct)
    {
        try
        {
            return await answers.AskAsync(request, ct);
        }
        catch (PolicyQuestionValidationException e)
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { ["question"] = [e.Message] }));
        }
        catch (AiServiceUnavailableException e)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The assistant is not available right now.",
                detail: e.Message);
        }
    }
}
