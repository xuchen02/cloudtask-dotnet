using CloudTask.Application.Abstractions;
using CloudTask.Application.Tenancy;
using CloudTask.Infrastructure.Persistence;
using CloudTask.Infrastructure.Security;
using CloudTask.Infrastructure.Tenancy;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers persistence (EF Core + PostgreSQL), tenancy, security and other infrastructure services.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<AppDbContext>(options => AppDbContextOptions.Configure(options, connectionString));
        services.AddScoped<IAppDbContext>(provider => provider.GetRequiredService<AppDbContext>());

        // One tenant context per request: the resolver writes it, everything else only reads it.
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(provider => provider.GetRequiredService<TenantContext>());
        services.AddScoped<ITenantResolver, TenantResolver>();

        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<ITokenService, JwtTokenService>(); // needs JwtOptions, configured by the host
        services.AddSingleton(TimeProvider.System);

        return services;
    }
}