using Microsoft.EntityFrameworkCore;

namespace CloudTask.Infrastructure.Persistence;

/// <summary>Single place for provider options, shared by the application and the design-time factory.</summary>
internal static class AppDbContextOptions
{
    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention();
}