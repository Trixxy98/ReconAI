using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Enums;
using ReconAI.Infrastructure.Persistence;

namespace ReconAI.Tests;

public sealed class FakeCurrentUser : ICurrentUser
{
    public Guid? UserId { get; set; }
    public Guid? OrganizationId { get; set; }
    public UserRole? Role { get; set; }
    public bool IsAuthenticated => UserId is not null;
    public string? IpAddress => "127.0.0.1";
}

public static class TestDb
{
    public static (AppDbContext db, FakeCurrentUser user) Create(string name)
    {
        var user = new FakeCurrentUser();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(name).Options;
        return (new AppDbContext(options, user), user);
    }
}
