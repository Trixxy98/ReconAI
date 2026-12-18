using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Imports;
using ReconAI.Infrastructure.Ai;
using ReconAI.Infrastructure.Auditing;
using ReconAI.Infrastructure.Documents;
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

        // Document processing: the AI service extracts, chunks and embeds; a background worker stores the result.
        var ai = config.GetSection(AiServiceOptions.Section);
        services.Configure<AiServiceOptions>(ai);
        services.AddHttpClient<IAiDocumentClient, AiDocumentClient>(c =>
            c.Timeout = TimeSpan.FromSeconds(ai.GetValue(nameof(AiServiceOptions.TimeoutSeconds), 900)));
        // Interactive: a reranked search takes ~2 s on CPU; fail fast instead of hanging the user's request.
        services.AddHttpClient<IAiSearchClient, AiSearchClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
        // Search + rerank + LLM: Claude answers in seconds, a small local model on CPU can take a minute or more.
        services.AddHttpClient<IAiAnswerClient, AiAnswerClient>(c => c.Timeout = TimeSpan.FromSeconds(180));
        // Two searches + rerank + a longer structured answer; a cold local model can take ~1.5 minutes.
        services.AddHttpClient<IAiInvestigationClient, AiInvestigationClient>(c => c.Timeout = TimeSpan.FromSeconds(240));
        if (ai.Get<AiServiceOptions>()?.IsConfigured == true)
        {
            services.AddSingleton<DocumentProcessingSignal>();
            services.AddSingleton<IDocumentProcessingSignal>(sp => sp.GetRequiredService<DocumentProcessingSignal>());
            services.AddHostedService<DocumentProcessingWorker>();
        }
        else
        {
            services.AddSingleton<IDocumentProcessingSignal, NoDocumentProcessing>();
        }
        return services;
    }
}
