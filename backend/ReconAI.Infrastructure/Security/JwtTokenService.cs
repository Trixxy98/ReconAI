using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;

namespace ReconAI.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "reconai";
    public string Audience { get; set; } = "reconai-web";
    public string SigningKey { get; set; } = "";
    public int ExpiryMinutes { get; set; } = 60;

    public SymmetricSecurityKey GetKey()
    {
        var bytes = Encoding.UTF8.GetBytes(SigningKey);
        if (bytes.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes. Set it via configuration/env.");
        return new SymmetricSecurityKey(bytes);
    }
}

public static class ReconClaims
{
    public const string OrganizationId = "org_id";
}

public sealed class JwtTokenService(IOptions<JwtOptions> options) : ITokenService
{
    public AccessToken CreateToken(User user)
    {
        var o = options.Value;
        var expires = DateTimeOffset.UtcNow.AddMinutes(o.ExpiryMinutes);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = o.Issuer,
            Audience = o.Audience,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(o.GetKey(), SecurityAlgorithms.HmacSha256),
            Subject = new ClaimsIdentity([
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(JwtRegisteredClaimNames.Name, user.FullName),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim(ReconClaims.OrganizationId, user.OrganizationId.ToString()),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
            ]),
        };
        return new AccessToken(new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }
}
