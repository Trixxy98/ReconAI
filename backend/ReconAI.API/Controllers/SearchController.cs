using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Search;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/search")]
[Authorize(Policy = Policies.ReadRecords)]
public class SearchController(SearchService search) : ControllerBase
{
    /// <summary>Search the organisation's documents; each result carries a citation.</summary>
    [HttpPost]
    public async Task<ActionResult<SearchResponseDto>> Search([FromBody] SearchQuery query, CancellationToken ct)
    {
        try
        {
            return await search.SearchAsync(query, ct);
        }
        catch (SearchValidationException e)
        {
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { ["query"] = [e.Message] }));
        }
        catch (AiServiceUnavailableException)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Search is not available right now (the AI service is starting or down). Try again shortly.");
        }
    }
}
