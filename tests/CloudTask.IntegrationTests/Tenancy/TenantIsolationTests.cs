using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;
using CloudTask.Domain.Users;
using CloudTask.Infrastructure;
using CloudTask.Infrastructure.Persistence;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Tenancy;

/// <summary>
/// Two organizations (Acme and Globex) with the same shape of data. Every test proves that
/// working inside one of them can neither see nor change the other's data.
/// </summary>
[Collection(DatabaseTestGroup.Name)]
public sealed class TenantIsolationTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Tenant _acme = null!;
    private Tenant _globex = null!;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _acme = await SeedTenantAsync("Acme", "acme", "ana@acme.test");
        _globex = await SeedTenantAsync("Globex", "globex", "gus@globex.test");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Queries_OnlyReturnDataOfTheCurrentOrganization()
    {
        await using var db = database.CreateDbContext(_acme.Organization.Id);

        Assert.Equal([_acme.Project.Id], await db.Projects.Select(p => p.Id).ToListAsync(Ct));
        Assert.Equal([_acme.Task.Id], await db.Tasks.Select(t => t.Id).ToListAsync(Ct));
        Assert.Equal([_acme.Owner.Id], await db.Memberships.Select(m => m.UserId).ToListAsync(Ct));
        Assert.All(await db.ActivityEntries.ToListAsync(Ct), entry => Assert.Equal(_acme.Organization.Id, entry.OrganizationId));
    }

    [Fact]
    public async Task Queries_CannotReachAnotherOrganizationsRowEvenById()
    {
        await using var db = database.CreateDbContext(_acme.Organization.Id);

        // Knowing (or guessing) an id is not enough: the filter is part of every query.
        Assert.Null(await db.Tasks.SingleOrDefaultAsync(t => t.Id == _globex.Task.Id, Ct));
        Assert.Null(await db.Projects.FindAsync([_globex.Project.Id], Ct));
        Assert.Empty(await db.Tasks.Where(t => t.OrganizationId == _globex.Organization.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Queries_WithoutResolvedTenant_ReturnNoTenantData()
    {
        await using var db = database.CreateDbContext();

        Assert.Equal(0, await db.Projects.CountAsync(Ct));
        Assert.Equal(0, await db.Tasks.CountAsync(Ct));
        Assert.Equal(0, await db.Memberships.CountAsync(Ct));
        Assert.Equal(0, await db.ActivityEntries.CountAsync(Ct));

        // Users and organizations are not tenant-owned, so they stay visible (needed to sign in and resolve tenants).
        Assert.Equal(2, await db.Users.CountAsync(Ct));
        Assert.Equal(2, await db.Organizations.CountAsync(Ct));
    }

    [Fact]
    public async Task SaveChanges_WithoutResolvedTenant_IsRejected()
    {
        await using var db = database.CreateDbContext();
        db.Projects.Add(Project.Create(_acme.Organization.Id, "Sneaky", null, _acme.Owner.Id, Now));

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal(1, await CountProjectsAsync(_acme));
    }

    [Fact]
    public async Task SaveChanges_AddingDataToAnotherOrganization_IsRejected()
    {
        await using var db = database.CreateDbContext(_acme.Organization.Id);
        db.Projects.Add(Project.Create(_globex.Organization.Id, "Planted", null, _acme.Owner.Id, Now));

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal(1, await CountProjectsAsync(_globex));
    }

    [Fact]
    public async Task SaveChanges_ModifyingAnotherOrganizationsData_IsRejected()
    {
        await using var db = database.CreateDbContext(_acme.Organization.Id);
        var foreignProject = await db.Projects
            .IgnoreQueryFilters([AppDbContext.TenantFilter])
            .SingleAsync(p => p.Id == _globex.Project.Id, Ct);

        foreignProject.UpdateDetails("Renamed by Acme", null, _acme.Owner.Id, Now);

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task SaveChanges_MovingDataToAnotherOrganization_IsRejected()
    {
        await using var db = database.CreateDbContext(_acme.Organization.Id);
        var task = await db.Tasks.SingleAsync(t => t.Id == _acme.Task.Id, Ct);

        // The domain offers no way to do this; simulate a bug that changes the tenant column directly.
        // (Projects cannot even try: OrganizationId is part of their alternate key, so EF refuses.)
        db.Entry(task).Property(t => t.OrganizationId).CurrentValue = _globex.Organization.Id;

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task SaveChanges_DeletingAnotherOrganizationsData_IsRejected()
    {
        await using var db = database.CreateDbContext(_acme.Organization.Id);
        var foreignTask = await db.Tasks
            .IgnoreQueryFilters([AppDbContext.TenantFilter])
            .SingleAsync(t => t.Id == _globex.Task.Id, Ct);

        db.Tasks.Remove(foreignTask);

        await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task BulkOperations_OnlyAffectTheCurrentOrganization()
    {
        await using (var db = database.CreateDbContext(_acme.Organization.Id))
        {
            // ExecuteDelete/ExecuteUpdate skip SaveChanges, but the query filter still narrows their WHERE clause.
            Assert.Equal(1, await db.Tasks.ExecuteDeleteAsync(Ct));
        }

        await using var globexDb = database.CreateDbContext(_globex.Organization.Id);
        Assert.Equal(1, await globexDb.Tasks.CountAsync(Ct));
    }

    [Fact]
    public async Task SaveChanges_InsideTheCurrentOrganization_Succeeds()
    {
        await using (var db = database.CreateDbContext(_acme.Organization.Id))
        {
            var project = await db.Projects.SingleAsync(p => p.Id == _acme.Project.Id, Ct);
            project.UpdateDetails("Website v2", null, _acme.Owner.Id, Now.AddMinutes(1));
            db.Projects.Add(Project.Create(_acme.Organization.Id, "Mobile app", null, _acme.Owner.Id, Now));
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(2, await CountProjectsAsync(_acme));
    }

    [Fact]
    public async Task Resolver_SetsTenantForMembers()
    {
        await using var services = BuildServices();
        await using var scope = services.CreateAsyncScope();
        var resolver = scope.ServiceProvider.GetRequiredService<ITenantResolver>();
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        Assert.True(await resolver.TryResolveAsync(_acme.Organization.Id, _acme.Owner.Id, Ct));

        Assert.True(tenant.IsResolved);
        Assert.Equal(_acme.Organization.Id, tenant.OrganizationId);
        Assert.Equal(_acme.Owner.Id, tenant.UserId);
        Assert.Equal(Role.Owner, tenant.Role);

        // The DbContext of the same request now sees exactly that organization.
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal([_acme.Project.Id], await db.Projects.Select(p => p.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Resolver_RefusesNonMembersAndUnknownOrganizations()
    {
        await using var services = BuildServices();
        await using var scope = services.CreateAsyncScope();
        var resolver = scope.ServiceProvider.GetRequiredService<ITenantResolver>();
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        Assert.False(await resolver.TryResolveAsync(_acme.Organization.Id, _globex.Owner.Id, Ct));
        Assert.False(await resolver.TryResolveAsync(Guid.CreateVersion7(), _acme.Owner.Id, Ct));

        Assert.False(tenant.IsResolved);
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Projects.CountAsync(Ct));
    }

    private ServiceProvider BuildServices() =>
        new ServiceCollection().AddInfrastructure(database.ConnectionString).BuildServiceProvider(validateScopes: true);

    private async Task<int> CountProjectsAsync(Tenant tenant)
    {
        await using var db = database.CreateDbContext(tenant.Organization.Id);
        return await db.Projects.CountAsync(Ct);
    }

    private async Task<Tenant> SeedTenantAsync(string name, string slug, string ownerEmail)
    {
        var owner = User.Register(ownerEmail, "hash", name + " owner", Now);
        var (organization, ownerMembership) = Organization.Create(name, slug, owner.Id, Now);
        var project = Project.Create(organization.Id, "Website", null, owner.Id, Now);
        var task = TaskItem.Create(project, "Launch", null, TaskPriority.Medium, null, owner.Id, Now);

        await using var db = database.CreateDbContext(organization.Id);
        db.AddRange(owner, organization, ownerMembership, project, task);
        await db.SaveChangesAsync(Ct);

        return new Tenant(owner, organization, project, task);
    }

    private sealed record Tenant(User Owner, Organization Organization, Project Project, TaskItem Task);
}