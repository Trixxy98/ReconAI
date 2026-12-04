using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ReconAI.API.Contracts;
using ReconAI.API.Security;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Auth;
using ReconAI.Domain.Entities;

namespace ReconAI.API.Controllers;

[ApiController]
[Route("api/v1/users")]
[Authorize(Policy = Policies.ManageOrganization)]
public class UsersController(IAppDbContext db, IPasswordHasher hasher, IAuditLogger audit) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<UserDto>> List(CancellationToken ct) =>
        await db.Users.AsNoTracking().OrderBy(u => u.Email)
            .Select(u => new UserDto(u.Id, u.Email, u.FullName, u.Role, u.IsActive, u.LastLoginAt))
            .ToListAsync(ct);

    [HttpPost]
    public async Task<ActionResult<UserDto>> Create(CreateUserRequest req, CancellationToken ct)
    {
        var email = AuthService.NormalizeEmail(req.Email);
        // Email is globally unique (it is the login key), so check across tenants without leaking which tenant.
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email, ct))
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Email is already registered.");

        var user = new User { Email = email, FullName = req.FullName.Trim(), Role = req.Role, PasswordHash = hasher.Hash(req.Password) };
        db.Users.Add(user);
        audit.Record(nameof(User), user.Id.ToString(), "Created", new { user.Email, Role = user.Role.ToString() });
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(List), null, new UserDto(user.Id, user.Email, user.FullName, user.Role, user.IsActive, null));
    }
}
