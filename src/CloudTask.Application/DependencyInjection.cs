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
        services.AddScoped<RegisterUserHandler>();
        return services;
    }
}