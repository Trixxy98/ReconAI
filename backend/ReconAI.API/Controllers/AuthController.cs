using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Auth;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController(AuthService auth, IAppDbContext db, ICurrentUser currentUser) : ControllerBase
{
    public sealed record LoginBody([Required, EmailAddress] string Email, [Required] string Password);

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    public async Task<ActionResult<LoginResponse>> Login(LoginBody body, CancellationToken ct)
    {
        var result = await auth.LoginAsync(new LoginRequest(body.Email, body.Password), ct);
        return result.IsSuccess
            ? Ok(result.Value)
            : Problem(statusCode: StatusCodes.Status401Unauthorized, title: result.Error);
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<ActionResult<UserInfo>> Me(CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == currentUser.UserId, ct);
        if (user is null || !user.IsActive) return Unauthorized();
        var org = await db.Organizations.FirstAsync(ct);
        return new UserInfo(user.Id, user.Email, user.FullName, user.Role, org.Id, org.Name);
    }
}
