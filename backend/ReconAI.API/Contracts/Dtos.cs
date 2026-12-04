using System.ComponentModel.DataAnnotations;
using ReconAI.Domain.Enums;

namespace ReconAI.API.Contracts;

public sealed record BankAccountDto(Guid Id, string Name, string BankName, string AccountNumberMasked, string Currency, DateTimeOffset CreatedAt);

public sealed record CreateBankAccountRequest(
    [Required, StringLength(200)] string Name,
    [Required, StringLength(200)] string BankName,
    [Required, RegularExpression(@"^[0-9\- ]{6,50}$")] string AccountNumber,
    [Required, RegularExpression("^[A-Z]{3}$")] string Currency);

public sealed record UserDto(Guid Id, string Email, string FullName, UserRole Role, bool IsActive, DateTimeOffset? LastLoginAt);

public sealed record CreateUserRequest(
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(200)] string FullName,
    [Required] UserRole Role,
    [Required, StringLength(128, MinimumLength = 12)] string Password);

public static class Masking
{
    /// <summary>Never return full account numbers to the browser (proposal §14 logging/redaction).</summary>
    public static string MaskAccountNumber(string n) =>
        n.Length <= 4 ? new string('•', n.Length) : new string('•', n.Length - 4) + n[^4..];
}
