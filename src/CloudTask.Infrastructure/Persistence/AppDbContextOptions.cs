using Microsoft.EntityFrameworkCore;

namespace CloudTask.Infrastructure.Persistence;

/// <summary>
/// Single place for provider options, shared by dependency injection, the design-time factory
/// and integration tests, so all three use exactly the same configuration.
/// </summary>
public static class AppDbContextOptions
{
    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention();

    /// <summary>Builds standalone options (no dependency injection container).</summary>
    public static DbContextOptions<AppDbContext> Create(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        Configure(builder, connectionString);
        return builder.Options;
    }
}