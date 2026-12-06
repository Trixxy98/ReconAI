using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Imports;
using ReconAI.Domain.Enums;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/imports")]
[Authorize(Policy = Policies.ReadRecords)]
public class ImportsController(ImportService imports, IAppDbContext db) : ControllerBase
{
    public const long MaxUploadBytes = 10 * 1024 * 1024;

    private static readonly JsonSerializerOptions MappingJson = new() { PropertyNameCaseInsensitive = true };

    public sealed class ImportForm
    {
        public IFormFile? File { get; set; }
        public Guid BankAccountId { get; set; }
        /// <summary>Optional JSON ColumnMapping, e.g. {"dateFormat":"dd/MM/yyyy","moneyIn":"Credit"}.</summary>
        public string? Mapping { get; set; }
        /// <summary>Reject (default) or Skip rows that are already in the account from an earlier file.</summary>
        public OverlapMode OverlapMode { get; set; } = OverlapMode.Reject;
    }

    public sealed record ImportBatchDto(
        Guid Id, Guid BankAccountId, TransactionSource Source, string FileName, int RowCount, int SkippedRowCount,
        DateOnly? PeriodStart, DateOnly? PeriodEnd, ImportStatus Status, DateTimeOffset CreatedAt);

    [HttpPost("bank-statement")]
    [Authorize(Policy = Policies.OperateReconciliation)]
    [RequestSizeLimit(MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes)]
    public Task<IActionResult> ImportBankStatement([FromForm] ImportForm form, CancellationToken ct) =>
        Import(form, TransactionSource.Bank, ct);

    [HttpPost("cashbook")]
    [Authorize(Policy = Policies.OperateReconciliation)]
    [RequestSizeLimit(MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes)]
    public Task<IActionResult> ImportCashbook([FromForm] ImportForm form, CancellationToken ct) =>
        Import(form, TransactionSource.Cashbook, ct);

    [HttpGet]
    public async Task<IReadOnlyList<ImportBatchDto>> List([FromQuery] Guid? bankAccountId, CancellationToken ct) =>
        await db.ImportBatches.AsNoTracking()
            .Where(b => bankAccountId == null || b.BankAccountId == bankAccountId)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new ImportBatchDto(b.Id, b.BankAccountId, b.Source, b.FileName, b.RowCount, b.SkippedRowCount,
                b.PeriodStart, b.PeriodEnd, b.Status, b.CreatedAt))
            .ToListAsync(ct);

    private async Task<IActionResult> Import(ImportForm form, TransactionSource source, CancellationToken ct)
    {
        if (form.File is null || form.File.Length == 0)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A non-empty file is required.");

        ColumnMapping? mapping = null;
        if (!string.IsNullOrWhiteSpace(form.Mapping))
        {
            try { mapping = JsonSerializer.Deserialize<ColumnMapping>(form.Mapping, MappingJson); }
            catch (JsonException) { return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Mapping is not valid JSON."); }
        }

        await using var stream = form.File.OpenReadStream();
        var outcome = await imports.ImportAsync(
            new ImportCommand(form.BankAccountId, source, form.File.FileName, stream, mapping, form.OverlapMode), ct);

        return outcome.Kind switch
        {
            ImportOutcomeKind.Imported => StatusCode(StatusCodes.Status201Created, outcome.Summary),
            ImportOutcomeKind.BankAccountNotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Bank account not found."),
            ImportOutcomeKind.UnsupportedFile => Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: outcome.Message),
            ImportOutcomeKind.AlreadyImported => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict, Title = outcome.Message,
                Extensions = { ["code"] = "already_imported", ["existingBatchId"] = outcome.ExistingBatchId },
            }),
            ImportOutcomeKind.Overlap => Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict, Title = outcome.Message,
                Extensions =
                {
                    ["code"] = "overlap", ["overlapCount"] = outcome.OverlapCount, ["newRowCount"] = outcome.NewRowCount,
                    ["overlappingRows"] = outcome.OverlappingRows,
                },
            }),
            _ => UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = $"The file was rejected: {outcome.TotalErrorCount} problem(s). Nothing was imported.",
                Extensions = { ["errors"] = outcome.Errors, ["totalErrorCount"] = outcome.TotalErrorCount },
            }),
        };
    }
}
