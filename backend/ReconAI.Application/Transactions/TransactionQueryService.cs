using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Transactions;

public sealed record TransactionQuery(
    Guid BankAccountId, TransactionSource Source, DateOnly? From = null, DateOnly? To = null,
    string? Search = null, int Page = 1, int PageSize = 50);

public sealed record TransactionDto(
    Guid Id, int? SourceRowNumber, DateOnly Date, decimal Amount, string Description, string? Reference,
    string? NormalizedDescription, string? NormalizedReference, string? VoucherNo, Guid? ImportBatchId);

/// <summary>Totals cover the whole filtered set (all pages), computed in the database, never in the browser.</summary>
public sealed record TransactionPage(
    IReadOnlyList<TransactionDto> Items, int Total, int Page, int PageSize, decimal TotalMoneyIn, decimal TotalMoneyOut);

public sealed class TransactionQueryService(IAppDbContext db)
{
    public const int MaxPageSize = 200;

    public Task<TransactionPage> QueryAsync(TransactionQuery q, CancellationToken ct) =>
        q.Source == TransactionSource.Bank
            ? Run(db.BankTransactions, q, t => new TransactionDto(t.Id, t.SourceRowNumber, t.TransactionDate, t.Amount,
                t.Description, t.Reference, t.NormalizedDescription, t.NormalizedReference, null, t.ImportBatchId), ct)
            : Run(db.CashbookTransactions, q, t => new TransactionDto(t.Id, t.SourceRowNumber, t.TransactionDate, t.Amount,
                t.Description, t.Reference, t.NormalizedDescription, t.NormalizedReference, t.VoucherNo, t.ImportBatchId), ct);

    private static async Task<TransactionPage> Run<T>(
        IQueryable<T> source, TransactionQuery q, Expression<Func<T, TransactionDto>> project, CancellationToken ct)
        where T : TransactionRecord
    {
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, MaxPageSize);

        var rows = source.Where(t => t.BankAccountId == q.BankAccountId);
        if (q.From is { } from) rows = rows.Where(t => t.TransactionDate >= from);
        if (q.To is { } to) rows = rows.Where(t => t.TransactionDate <= to);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim().ToUpperInvariant();
            rows = rows.Where(t => t.Description.ToUpper().Contains(term)
                                   || (t.Reference != null && t.Reference.ToUpper().Contains(term)));
        }

        var total = await rows.CountAsync(ct);
        var moneyIn = await rows.Where(t => t.Amount > 0).SumAsync(t => t.Amount, ct);
        var moneyOut = -await rows.Where(t => t.Amount < 0).SumAsync(t => t.Amount, ct);

        var items = await rows
            .OrderBy(t => t.TransactionDate).ThenBy(t => t.SourceRowNumber)
            .Skip((page - 1) * size).Take(size)
            .Select(project)
            .ToListAsync(ct);

        return new TransactionPage(items, total, page, size, moneyIn, moneyOut);
    }
}
