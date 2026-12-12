using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Documents;
using ReconAI.Domain.Enums;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/documents")]
[Authorize(Policy = Policies.ReadRecords)]
public class DocumentsController(DocumentService documents) : ControllerBase
{
    public const long MaxRequestBytes = DocumentService.MaxBytes + 64 * 1024;

    public sealed class UploadForm
    {
        public IFormFile? File { get; set; }
        public DocumentType DocumentType { get; set; } = DocumentType.Other;
    }

    [HttpPost]
    [Authorize(Policy = Policies.ManageDocuments)]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public async Task<IActionResult> Upload([FromForm] UploadForm form, CancellationToken ct)
    {
        if (form.File is null)
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { ["file"] = ["A file is required."] }));

        UploadOutcome outcome;
        try
        {
            await using var stream = form.File.OpenReadStream();
            outcome = await documents.UploadAsync(new UploadDocumentCommand(form.File.FileName, stream, form.DocumentType), ct);
        }
        catch (StorageUnavailableException e)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: e.Message);
        }

        return outcome.Kind switch
        {
            UploadOutcomeKind.Uploaded => CreatedAtAction(nameof(Get), new { id = outcome.Document!.Id }, outcome.Document),
            UploadOutcomeKind.Duplicate => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict, Title = outcome.Message,
                Extensions = { ["existingDocumentId"] = outcome.ExistingId },
            }),
            _ => UnprocessableEntity(new ProblemDetails { Status = StatusCodes.Status422UnprocessableEntity, Title = outcome.Message }),
        };
    }

    [HttpGet]
    public Task<IReadOnlyList<DocumentDto>> List([FromQuery] DocumentType? type, [FromQuery] DocumentStatus? status, CancellationToken ct) =>
        documents.ListAsync(type, status, ct);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DocumentDto>> Get(Guid id, CancellationToken ct) =>
        await documents.GetAsync(id, ct) is { } d ? d : NotFound();

    [HttpPost("{id:guid}/reprocess")]
    [Authorize(Policy = Policies.ManageDocuments)]
    public async Task<IActionResult> Reprocess(Guid id, CancellationToken ct) =>
        await documents.ReprocessAsync(id, ct) switch
        {
            ReprocessOutcome.Queued => Accepted(),
            ReprocessOutcome.Busy => Conflict(new ProblemDetails
                { Status = StatusCodes.Status409Conflict, Title = "The document is already waiting or being processed." }),
            _ => NotFound(),
        };

    [HttpGet("{id:guid}/chunks")]
    public async Task<ActionResult<IReadOnlyList<DocumentChunkDto>>> Chunks(Guid id, CancellationToken ct) =>
        await documents.ChunksAsync(id, ct) is { } chunks ? Ok(chunks) : NotFound();

    /// <summary>Downloads the original file, always as an attachment (never rendered inline by the browser).</summary>
    [HttpGet("{id:guid}/content")]
    public async Task<IActionResult> Content(Guid id, CancellationToken ct)
    {
        try
        {
            var file = await documents.OpenAsync(id, ct);
            if (file is null) return NotFound();
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(file.Content, file.ContentType, file.FileName);
        }
        catch (FileNotFoundException)
        {
            return Problem(statusCode: StatusCodes.Status410Gone, title: "The stored file is missing.");
        }
        catch (StorageUnavailableException e)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: e.Message);
        }
    }
}
