using CloudTask.Application.Common;
using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;
using CloudTask.Domain.Users;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;

using Npgsql;

namespace CloudTask.IntegrationTests.Persistence;

/// <summary>Round-trips the domain model through EF Core and a real PostgreSQL.</summary>
[Collection(DatabaseTestGroup.Name)]
public sealed class PersistenceTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task SaveChanges_PersistsEntitiesAndTheirActivityTogether()
    {
        var seed = await SeedAsync();

        Assert.Empty(seed.Task.PendingActivity);
        Assert.Empty(seed.Project.PendingActivity);

        await using var db = database.CreateDbContext(seed.Organization.Id);
        var task = await db.Tasks.SingleAsync(t => t.Id == seed.Task.Id, Ct);
        Assert.Equal(seed.Organization.Id, task.OrganizationId);
        Assert.Equal("Write API docs", task.Title);
        Assert.Equal(TaskPriority.High, task.Priority);
        Assert.Equal(TaskItemStatus.Todo, task.Status);
        Assert.Equal(seed.Member.Id, task.AssigneeId);
        Assert.Equal(new DateOnly(2027, 1, 15), task.DueDate);

        var activity = await db.ActivityEntries
            .Where(entry => entry.OrganizationId == seed.Organization.Id)
            .ToListAsync(Ct);
        Assert.Equal(3, activity.Count);
        Assert.Contains(activity, e => e.EntityType == ActivityEntityType.Project && e.Action == ActivityAction.Created);
        Assert.Contains(activity, e => e.EntityType == ActivityEntityType.Task && e.Action == ActivityAction.Created);

        var assigned = Assert.Single(activity, e => e.Action == ActivityAction.Assigned);
        Assert.Equal(new FieldChange("AssigneeId", null, seed.Member.Id.ToString()), Assert.Single(assigned.Changes));
    }

    [Fact]
    public async Task ConcurrentUpdates_SecondWriterGetsConcurrencyConflict()
    {
        var seed = await SeedAsync();

        await using var first = database.CreateDbContext(seed.Organization.Id);
        await using var second = database.CreateDbContext(seed.Organization.Id);
        var firstCopy = await first.Tasks.SingleAsync(t => t.Id == seed.Task.Id, Ct);
        var secondCopy = await second.Tasks.SingleAsync(t => t.Id == seed.Task.Id, Ct);

        firstCopy.ChangeStatus(TaskItemStatus.InProgress, seed.Owner.Id, Now.AddMinutes(1));
        await first.SaveChangesAsync(Ct);

        secondCopy.UpdateDetails("Edited from a stale copy", null, TaskPriority.Low, null, seed.Owner.Id, Now.AddMinutes(2));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Database_RejectsTaskWhoseProjectBelongsToAnotherOrganization()
    {
        var seed = await SeedAsync();
        var (otherOrganization, otherOwner) = Organization.Create("Globex", "globex", seed.Owner.Id, Now);
        await using var db = database.CreateDbContext(otherOrganization.Id);
        db.AddRange(otherOrganization, otherOwner);
        await db.SaveChangesAsync(Ct);

        // Bypass the domain on purpose: this proves the database itself enforces tenancy.
        var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO tasks (id, project_id, title, status, priority, created_at, updated_at, organization_id)
            VALUES ({Guid.CreateVersion7()}, {seed.Project.Id}, {"Cross-tenant task"}, 0, 1, {Now}, {Now}, {otherOrganization.Id})
            """,
            Ct));

        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
    }

    [Fact]
    public async Task Database_RejectsDuplicateEmail_AsConflict()
    {
        await SeedAsync();
        await using var db = database.CreateDbContext();
        db.Users.Add(User.Register("ANA@example.com", "hash", "Another Ana", Now));

        // The unique index (citext, so case-insensitive) decides; the context reports it as a conflict (409).
        var exception = await Assert.ThrowsAsync<ConflictException>(() => db.SaveChangesAsync(Ct));

        var databaseError = Assert.IsType<PostgresException>(Assert.IsType<DbUpdateException>(exception.InnerException).InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, databaseError.SqlState);
    }

    [Fact]
    public async Task Database_RejectsRemovingAMemberWhoStillHasAssignedTasks()
    {
        var seed = await SeedAsync();
        await using var db = database.CreateDbContext(seed.Organization.Id);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Memberships
            .Where(m => m.OrganizationId == seed.Organization.Id && m.UserId == seed.Member.Id)
            .ExecuteDeleteAsync(Ct));

        // ON DELETE RESTRICT reports restrict_violation (23001); NO ACTION would report 23503.
        Assert.Equal(PostgresErrorCodes.RestrictViolation, exception.SqlState);
    }

    [Fact]
    public async Task Migrations_AreUpToDateWithTheModel()
    {
        await using var db = database.CreateDbContext();

        // Fails when an entity or configuration changed but nobody ran `dotnet ef migrations add`.
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
    }

    private async Task<Seed> SeedAsync()
    {
        var owner = User.Register("ana@example.com", "hash", "Ana", Now);
        var member = User.Register("bob@example.com", "hash", "Bob", Now);
        var (organization, ownerMembership) = Organization.Create("Acme", "acme", owner.Id, Now);
        var memberMembership = Membership.Create(organization.Id, member.Id, Role.Member, Now);
        var project = Project.Create(organization.Id, "Website", null, owner.Id, Now);
        var task = TaskItem.Create(project, "Write API docs", null, TaskPriority.High, new DateOnly(2027, 1, 15), owner.Id, Now);
        task.AssignTo(memberMembership, owner.Id, Now);

        await using var db = database.CreateDbContext(organization.Id);
        db.AddRange(owner, member, organization, ownerMembership, memberMembership, project, task);
        await db.SaveChangesAsync(Ct);

        return new Seed(owner, member, organization, project, task);
    }

    private sealed record Seed(User Owner, User Member, Organization Organization, Project Project, TaskItem Task);
}