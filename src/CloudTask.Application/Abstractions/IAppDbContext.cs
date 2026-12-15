using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;
using CloudTask.Domain.Users;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CloudTask.Application.Abstractions;

/// <summary>
/// The unit of work use cases depend on. Implemented by the EF Core context in Infrastructure,
/// which also applies tenant filters and the tenant write guard (ADR-011).
/// </summary>
public interface IAppDbContext
{
    DbSet<User> Users { get; }

    DbSet<Organization> Organizations { get; }

    DbSet<Membership> Memberships { get; }

    DbSet<Project> Projects { get; }

    DbSet<TaskItem> Tasks { get; }

    DbSet<ActivityEntry> ActivityEntries { get; }

    DbSet<RefreshToken> RefreshTokens { get; }

    /// <summary>For explicit transactions around several bulk statements (ExecuteUpdate/ExecuteDelete).</summary>
    DatabaseFacade Database { get; }

    /// <summary>Change-tracking entry of an entity; used to read and set shadow properties such as a task's version.</summary>
    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;

    /// <summary>Saves all changes in one transaction. A unique-constraint violation surfaces as <see cref="Common.ConflictException"/>.</summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}