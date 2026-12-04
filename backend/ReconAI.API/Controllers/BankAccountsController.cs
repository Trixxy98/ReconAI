using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ReconAI.API.Contracts;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/bank-accounts")]
[Authorize(Policy = Policies.ReadRecords)]
public class BankAccountsController(IAppDbContext db, IAuditLogger audit) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<BankAccountDto>> List(CancellationToken ct) =>
        (await db.BankAccounts.AsNoTracking().OrderBy(b => b.Name).ToListAsync(ct))
        .Select(ToDto).ToList();

    [HttpPost]
    [Authorize(Policy = Policies.ManageOrganization)]
    public async Task<ActionResult<BankAccountDto>> Create(CreateBankAccountRequest req, CancellationToken ct)
    {
        var number = req.AccountNumber.Trim();
        if (await db.BankAccounts.AnyAsync(b => b.AccountNumber == number, ct))
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Bank account already exists.");

        // OrganizationId is stamped from the JWT by AppDbContext — not taken from the request.
        var account = new BankAccount
        {
            Name = req.Name.Trim(), BankName = req.BankName.Trim(), AccountNumber = number, Currency = req.Currency,
        };
        db.BankAccounts.Add(account);
        audit.Record(nameof(BankAccount), account.Id.ToString(), "Created",
            new { account.Name, account.BankName, account.Currency, AccountNumber = Masking.MaskAccountNumber(number) });
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(List), null, ToDto(account));
    }

    private static BankAccountDto ToDto(BankAccount b) =>
        new(b.Id, b.Name, b.BankName, Masking.MaskAccountNumber(b.AccountNumber), b.Currency, b.CreatedAt);
}
