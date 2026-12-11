using CloudTask.Application.Auth;
using CloudTask.Application.Users;

using FluentValidation;

using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.Application;

public static class DependencyInjection
{
    /// <summary>Registers use-case handlers and request validators.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, ServiceLifetime.Singleton);

        services.AddScoped<TokenIssuer>();
        services.AddScoped<RegisterUserHandler>();
        services.AddScoped<LoginHandler>();
        services.AddScoped<RefreshHandler>();
        services.AddScoped<LogoutHandler>();
        services.AddScoped<GetCurrentUserHandler>();

        return services;
    }
}