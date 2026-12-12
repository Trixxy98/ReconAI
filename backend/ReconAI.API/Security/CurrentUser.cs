using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Security;

namespace ReconAI.API.Security;

/// <summary>
/// Reads identity exclusively from the validated JWT. Request bodies can never set the tenant.
/// Background work (no HTTP request) uses the organisation its scope entered, and has no user.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor accessor, BackgroundTenant background) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId => ParseGuid(JwtRegisteredClaimNames.Sub);

    public Guid? OrganizationId =>
        accessor.HttpContext is null ? background.OrganizationId : ParseGuid(ReconClaims.OrganizationId);

    public UserRole? Role =>
        IsAuthenticated && Enum.TryParse<UserRole>(Principal!.FindFirstValue(ClaimTypes.Role), out var r) ? r : null;

    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    private Guid? ParseGuid(string claim) =>
        IsAuthenticated && Guid.TryParse(Principal!.FindFirstValue(claim), out var g) ? g : null;
}
