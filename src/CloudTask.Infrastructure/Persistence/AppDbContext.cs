using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;
using CloudTask.Domain.Users;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.Infrastructure.Persistence;

/// <summary>
/// EF Core unit of work for CloudTask. Mapping lives in <c>Configurations/</c>, one class per entity.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<Membership> Memberships => Set<Membership>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<TaskItem> Tasks => Set<TaskItem>();

    public DbSet<ActivityEntry> ActivityEntries => Set<ActivityEntry>();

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

        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        trackedEntities.ForEach(entity => entity.ClearPendingActivity());
        return result;
    }

    /// <summary>The synchronous path is not used; it is blocked so activity can never be skipped by accident.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync so activity entries are persisted.");

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("citext");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}