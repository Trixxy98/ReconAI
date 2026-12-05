using Microsoft.Extensions.DependencyInjection;
using ReconAI.Application.Auth;
using ReconAI.Application.Imports;

namespace ReconAI.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<AuthService>();
        services.AddScoped<ImportService>();
        return services;
    }
}
