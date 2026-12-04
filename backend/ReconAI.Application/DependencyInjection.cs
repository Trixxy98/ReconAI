using Microsoft.Extensions.DependencyInjection;
using ReconAI.Application.Auth;

namespace ReconAI.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<AuthService>();
        return services;
    }
}
