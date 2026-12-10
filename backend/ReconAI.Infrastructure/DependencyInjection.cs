using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Imports;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Imports;
using ReconAI.Infrastructure.Persistence;
using ReconAI.Infrastructure.Security;
using ReconAI.Infrastructure.Storage;

namespace ReconAI.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var cs = config.GetConnectionString("Postgres")
                 ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");

        services.AddDbContext<AppDbContext>(o => o
            .UseNpgsql(cs, npgsql => npgsql.UseVector())
            .UseSnakeCaseNamingConvention());
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddScoped<IAuditLogger, AuditLogger>();
        services.AddScoped<DevDataSeeder>();
        services.AddSingleton<ITableReader, CsvTableReader>();
        services.AddSingleton<ITableReader, XlsxTableReader>();
        services.Configure<StorageOptions>(config.GetSection(StorageOptions.Section));
        services.AddSingleton<S3ObjectStorage>();
        services.AddSingleton<IObjectStorage>(sp => sp.GetRequiredService<S3ObjectStorage>());
        return services;
    }
}
