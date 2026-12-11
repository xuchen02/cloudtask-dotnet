using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;
using CloudTask.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using Testcontainers.PostgreSql;

namespace CloudTask.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one disposable PostgreSQL container for the whole "Database" test collection,
/// applies the EF Core migrations from scratch, and lets tests reset all data.
/// </summary>
public sealed class PostgresDatabaseFixture : IAsyncLifetime
{
    // Same image as docker-compose.yml, so tests run against the version used in development.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    private DbContextOptions<AppDbContext>? _options;

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();

        // Same provider configuration as the API (AppDbContextOptions is used by AddInfrastructure too).
        _options = AppDbContextOptions.Create(ConnectionString);

        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Stands in for the caller when a test works inside an organization.</summary>
    public static Guid TestUserId { get; } = Guid.CreateVersion7();

    /// <summary>
    /// A fresh context with its own change tracker, as a new HTTP request would get.
    /// Pass an organization to work inside that tenant. Without one the tenant is unresolved,
    /// so tenant data is invisible and tenant writes are refused, like a request before resolution.
    /// </summary>
    public AppDbContext CreateDbContext(Guid? organizationId = null)
    {
        var tenant = new TenantContext();
        if (organizationId is { } id)
        {
            tenant.Set(id, TestUserId, Role.Owner);
        }

        return new AppDbContext(_options ?? throw new InvalidOperationException("Fixture not initialized."), tenant);
    }

    /// <summary>Deletes all rows from every application table, keeping the schema.</summary>
    public async Task ResetAsync()
    {
        await using var db = CreateDbContext();

        var tables = db.Model.GetEntityTypes()
            .Select(entityType => entityType.GetTableName())
            .Where(name => name is not null)
            .Distinct()
            .Select(name => $"\"{name}\"");

        // Table names come from the EF model, never from user input.
        var sql = "TRUNCATE TABLE " + string.Join(", ", tables) + " CASCADE";
        await db.Database.ExecuteSqlRawAsync(sql);
    }
}

/// <summary>Tests that share the PostgreSQL container run one after another, so resets never collide.</summary>
[CollectionDefinition(Name)]
public sealed class DatabaseTestGroup : ICollectionFixture<PostgresDatabaseFixture>
{
    public const string Name = "Database";
}