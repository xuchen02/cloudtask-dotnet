using CloudTask.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers persistence (EF Core + PostgreSQL) and other infrastructure services.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<AppDbContext>(options => AppDbContextOptions.Configure(options, connectionString));

        return services;
    }
}