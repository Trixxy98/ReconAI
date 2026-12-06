using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ReconAI.API.Security;
using ReconAI.Application.Transactions;
using ReconAI.Domain.Enums;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/transactions")]
[Authorize(Policy = Policies.ReadRecords)]
public class TransactionsController(TransactionQueryService queries) : ControllerBase
{

    [HttpGet("bank")]
    public Task<TransactionPage> Bank([FromQuery] Guid bankAccountId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        queries.QueryAsync(new TransactionQuery(bankAccountId, TransactionSource.Bank, from, to, search, page, pageSize), ct);

    [HttpGet("cashbook")]
    public Task<TransactionPage> Cashbook([FromQuery] Guid bankAccountId, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        queries.QueryAsync(new TransactionQuery(bankAccountId, TransactionSource.Cashbook, from, to, search, page, pageSize), ct);
}
