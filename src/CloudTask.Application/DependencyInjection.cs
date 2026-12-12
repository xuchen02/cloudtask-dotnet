using System.Reflection;

using CloudTask.Application.Auth;

using FluentValidation;

using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.Application;

public static class DependencyInjection
{
    /// <summary>Registers use-case handlers and request validators.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.AddValidatorsFromAssembly(assembly, ServiceLifetime.Singleton);
        services.AddScoped<TokenIssuer>();

        // Convention: every public "...Handler" class is a use case, one per request (scoped).
        foreach (var handler in UseCaseHandlers(assembly))
        {
            services.AddScoped(handler);
        }

        return services;
    }

    internal static IEnumerable<Type> UseCaseHandlers(Assembly assembly) =>
        assembly.GetExportedTypes().Where(type =>
            type is { IsClass: true, IsAbstract: false } && type.Name.EndsWith("Handler", StringComparison.Ordinal));
}