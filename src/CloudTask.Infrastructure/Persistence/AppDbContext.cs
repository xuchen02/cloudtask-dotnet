using System.Reflection;

using CloudTask.Application.Abstractions;
using CloudTask.Application.Common;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Common;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;
using CloudTask.Domain.Users;

using Microsoft.EntityFrameworkCore;

using Npgsql;

namespace CloudTask.Infrastructure.Persistence;

/// <summary>
/// EF Core unit of work for CloudTask. Mapping lives in <c>Configurations/</c>, one class per entity.
/// Tenant isolation is enforced here in two directions:
/// <list type="bullet">
/// <item><b>Reads:</b> every <see cref="ITenantOwned"/> entity has a query filter on the current organization.</item>
/// <item><b>Writes:</b> <see cref="SaveChangesAsync(bool, CancellationToken)"/> rejects changes to other organizations' data.</item>
/// </list>
/// Both fail closed: with no resolved tenant, queries return nothing and tenant writes are refused.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant) : DbContext(options), IAppDbContext
{
    /// <summary>Name of the query filter; use <c>IgnoreQueryFilters([TenantFilter])</c> only for deliberate cross-tenant reads.</summary>
    public const string TenantFilter = TenantFilters.Name;

    private static readonly MethodInfo ApplyTenantFilterMethod =
        typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;

    public DbSet<User> Users => Set<User>();

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<Membership> Memberships => Set<Membership>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<TaskItem> Tasks => Set<TaskItem>();

    public DbSet<ActivityEntry> ActivityEntries => Set<ActivityEntry>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    /// <summary>
    /// Read by the query filters each time a query runs. <see cref="Guid.Empty"/> while unresolved,
    /// which matches no row, so a forgotten tenant resolution leaks nothing.
    /// </summary>
    private Guid CurrentOrganizationId => tenant.IsResolved ? tenant.OrganizationId : Guid.Empty;

    /// <summary>
    /// Saves changes and, in the same transaction, the activity entries recorded by tracked entities.
    /// Because both are written by one SaveChanges call, a change can never be stored without its history.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var trackedEntities = ChangeTracker.Entries<TrackedTenantEntity>()
            .Select(entry => entry.Entity)
            .Where(entity => entity.PendingActivity.Count > 0)
            .ToList();

        ActivityEntries.AddRange(trackedEntities.SelectMany(entity => entity.PendingActivity));

        EnsureWritesStayInCurrentTenant();

        int result;
        try
        {
            result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two requests raced past an existence check; the unique index decided. Callers answer 409.
            throw new ConflictException("A record with the same unique value already exists.", exception);
        }

        trackedEntities.ForEach(entity => entity.ClearPendingActivity());
        return result;
    }

    /// <summary>The synchronous path is not used; it is blocked so activity and tenant checks can never be skipped.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync so activity entries are persisted and tenant isolation is checked.");

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("citext");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // Applied to every tenant-owned entity automatically, so a new entity cannot be forgotten.
        var tenantOwnedTypes = modelBuilder.Model.GetEntityTypes()
            .Where(entityType => entityType.BaseType is null && typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType))
            .Select(entityType => entityType.ClrType)
            .ToList();

        foreach (var clrType in tenantOwnedTypes)
        {
            ApplyTenantFilterMethod.MakeGenericMethod(clrType).Invoke(this, [modelBuilder]);
        }
    }

    private void ApplyTenantFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantOwned =>
        modelBuilder.Entity<TEntity>().HasQueryFilter(
            TenantFilter,
            entity => EF.Property<Guid>(entity, nameof(ITenantOwned.OrganizationId)) == CurrentOrganizationId);

    private void EnsureWritesStayInCurrentTenant()
    {
        var tenantWrites = ChangeTracker.Entries<ITenantOwned>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (tenantWrites.Count == 0)
        {
            return;
        }

        if (!tenant.IsResolved)
        {
            throw new TenantIsolationException(
                $"Cannot save {tenantWrites[0].Metadata.ClrType.Name}: no tenant is resolved for this operation.");
        }

        foreach (var entry in tenantWrites)
        {
            var organizationProperty = entry.Property(nameof(ITenantOwned.OrganizationId));
            var current = (Guid)organizationProperty.CurrentValue!;
            var original = entry.State == EntityState.Added ? current : (Guid)organizationProperty.OriginalValue!;

            if (current != tenant.OrganizationId || original != tenant.OrganizationId)
            {
                throw new TenantIsolationException(
                    $"Cannot save {entry.Metadata.ClrType.Name}: it belongs to another organization.");
            }
        }
    }
}