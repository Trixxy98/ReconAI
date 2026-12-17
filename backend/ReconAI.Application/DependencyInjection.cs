using Microsoft.Extensions.DependencyInjection;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Auth;
using ReconAI.Application.Dashboard;
using ReconAI.Application.Documents;
using ReconAI.Application.Imports;
using ReconAI.Application.Reconciliation;
using ReconAI.Application.Answers;
using ReconAI.Application.Investigations;
using ReconAI.Application.Search;
using ReconAI.Application.Transactions;

namespace ReconAI.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<AuthService>();
        services.AddScoped<ImportService>();
        services.AddScoped<TransactionQueryService>();
        services.AddScoped<ReconciliationService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<DocumentService>();
        services.AddScoped<DocumentProcessor>();
        services.AddScoped<SearchService>();
        services.AddScoped<PolicyAnswerService>();
        services.AddScoped<InvestigationService>();
        services.AddScoped<BackgroundTenant>();
        return services;
    }
}
