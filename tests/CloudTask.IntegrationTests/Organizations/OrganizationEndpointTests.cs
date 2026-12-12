using System.Net;

using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.IntegrationTests.Organizations;

[Collection(DatabaseTestGroup.Name)]
public sealed class OrganizationEndpointTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private const string Organizations = "/api/v1/organizations";

    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _http = _factory.CreateClient();
        _api = new ApiTestClient(_http);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Create_MakesTheCallerOwner_AndListsItAsTheirs()
    {
        var ana = await _api.SignUpAsync("ana@example.com");

        var created = await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, Organizations, ana, new { name = "Acme Corp", slug = "acme-corp" });
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal("Owner", created.GetProperty("myRole").GetString()); // enums travel as strings
        var mine = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, Organizations, ana);
        Assert.Equal(id, Assert.Single(mine.EnumerateArray()).GetProperty("id").GetGuid());
        var fetched = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Organizations}/{id}", ana);
        Assert.Equal("acme-corp", fetched.GetProperty("slug").GetString());
    }

    [Fact]
    public async Task Create_RejectsDuplicateAndInvalidSlugs()
    {
        var ana = await _api.SignUpAsync("ana@example.com");
        await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, Organizations, ana, new { name = "Acme", slug = "acme" });

        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post, Organizations, ana, new { name = "Other", slug = "acme" });
        var invalid = await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, Organizations, ana, new { name = "Bad", slug = "Not A Slug" });
        Assert.True(invalid.GetProperty("errors").TryGetProperty("slug", out _));
    }

    [Fact]
    public async Task NonMembers_Get404_OnEveryOrganizationRoute_ExactlyLikeAnUnknownOrganization()
    {
        var ana = await _api.SignUpAsync("ana@example.com");
        var bob = await _api.SignUpAsync("bob@example.com");
        var acme = await CreateOrganizationAsync(ana, "acme");
        var anaId = await UserIdAsync("ana@example.com");

        foreach (var orgId in new[] { acme, Guid.CreateVersion7() })
        {
            var root = $"{Organizations}/{orgId}";
            await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, root, bob);
            await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Patch, root, bob, new { name = "Hacked" });
            await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Delete, root, bob);
            await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{root}/members", bob);
            await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{root}/members", bob, new { email = "bob@example.com", role = "Admin" });
            await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Delete, $"{root}/members/{anaId}", bob);
        }

        Assert.Empty((await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, Organizations, bob)).EnumerateArray());
        var unchanged = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Organizations}/{acme}", ana);
        Assert.Equal("acme", unchanged.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Members_SeeTheOrganization_ButOnlyAdminsCanRenameIt()
    {
        var (acme, owner) = await CreateWithOwnerAsync();
        var viewer = await JoinAsync(acme, owner, "vera@example.com", "Viewer");
        var member = await JoinAsync(acme, owner, "max@example.com", "Member");
        var admin = await JoinAsync(acme, owner, "ada@example.com", "Admin");
        var root = $"{Organizations}/{acme}";

        Assert.Equal("Viewer", (await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, root, viewer)).GetProperty("myRole").GetString());
        Assert.Equal(4, (await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{root}/members", viewer)).GetArrayLength());

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Patch, root, viewer, new { name = "Viewer rename" });
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Patch, root, member, new { name = "Member rename" });
        var renamed = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, root, admin, new { name = "Acme Renamed" });
        Assert.Equal("Acme Renamed", renamed.GetProperty("name").GetString());
        Assert.Equal("acme", renamed.GetProperty("slug").GetString());
    }

    [Fact]
    public async Task AddMember_FollowsTheRolePolicy()
    {
        var (acme, owner) = await CreateWithOwnerAsync();
        var admin = await JoinAsync(acme, owner, "ada@example.com", "Admin");
        await _api.SignUpAsync("max@example.com");
        await _api.SignUpAsync("eve@example.com");
        var members = $"{Organizations}/{acme}/members";

        var added = await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, members, admin, new { email = "MAX@example.com", role = "Member" });
        Assert.Equal("max@example.com", added.GetProperty("email").GetString());

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, members, admin, new { email = "eve@example.com", role = "Admin" });
        await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, members, owner, new { email = "eve@example.com", role = "Admin" });
        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post, members, owner, new { email = "max@example.com", role = "Viewer" });
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, members, owner, new { email = "ghost@example.com", role = "Member" });
        await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, members, owner, new { email = "ghost@example.com", role = "Owner" });
    }

    [Fact]
    public async Task ChangeRole_FollowsTheRolePolicy()
    {
        var (acme, owner) = await CreateWithOwnerAsync();
        var admin = await JoinAsync(acme, owner, "ada@example.com", "Admin");
        await JoinAsync(acme, owner, "max@example.com", "Member");
        await JoinAsync(acme, owner, "eve@example.com", "Admin");
        var members = $"{Organizations}/{acme}/members";
        var (max, eve, ana) = (await UserIdAsync("max@example.com"), await UserIdAsync("eve@example.com"), await UserIdAsync("ana@example.com"));

        var promoted = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{members}/{max}", admin, new { role = "Viewer" });
        Assert.Equal("Viewer", promoted.GetProperty("role").GetString());

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Patch, $"{members}/{max}", admin, new { role = "Admin" });  // Admin cannot create Admins
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Patch, $"{members}/{eve}", admin, new { role = "Member" }); // nor manage Admins
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Patch, $"{members}/{ana}", owner, new { role = "Admin" }); // the Owner is untouchable
        await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Patch, $"{members}/{max}", owner, new { role = "Owner" });
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Patch, $"{members}/{Guid.CreateVersion7()}", owner, new { role = "Member" });
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{members}/{eve}", owner, new { role = "Member" });
    }

    [Fact]
    public async Task RemoveMember_RevokesAccess_AndRespectsRolesAndAssignedTasks()
    {
        var (acme, owner) = await CreateWithOwnerAsync();
        var admin = await JoinAsync(acme, owner, "ada@example.com", "Admin");
        var max = await JoinAsync(acme, owner, "max@example.com", "Member");
        await JoinAsync(acme, owner, "tom@example.com", "Member");
        var members = $"{Organizations}/{acme}/members";
        var (maxId, tomId, anaId) = (await UserIdAsync("max@example.com"), await UserIdAsync("tom@example.com"), await UserIdAsync("ana@example.com"));
        await AssignTaskAsync(acme, tomId);

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"{members}/{anaId}", admin);
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"{members}/{anaId}", max);
        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Delete, $"{members}/{tomId}", admin);

        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"{members}/{maxId}", admin);

        // The removed member's still-valid access token no longer opens the organization.
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Organizations}/{acme}", max);
    }

    [Fact]
    public async Task Delete_OnlyTheOwner_AndAllOrganizationDataGoes()
    {
        var (acme, owner) = await CreateWithOwnerAsync();
        var admin = await JoinAsync(acme, owner, "ada@example.com", "Admin");
        await AssignTaskAsync(acme, await UserIdAsync("ada@example.com"));
        var (globex, _) = await CreateWithOwnerAsync("gus@example.com", "globex");

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"{Organizations}/{acme}", admin);
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"{Organizations}/{acme}", owner);

        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Organizations}/{acme}", owner);
        await using var db = database.CreateDbContext(acme);
        Assert.Equal(0, await db.Memberships.CountAsync(Ct));
        Assert.Equal(0, await db.Projects.CountAsync(Ct));
        Assert.Equal(0, await db.Tasks.CountAsync(Ct));
        Assert.Equal(0, await db.ActivityEntries.CountAsync(Ct));
        Assert.True(await db.Organizations.AnyAsync(o => o.Id == globex, Ct)); // other tenants untouched
    }

    private async Task<Guid> CreateOrganizationAsync(string token, string slug) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, Organizations, token, new { name = slug, slug })).GetProperty("id").GetGuid();

    private async Task<(Guid OrganizationId, string OwnerToken)> CreateWithOwnerAsync(string ownerEmail = "ana@example.com", string slug = "acme")
    {
        var owner = await _api.SignUpAsync(ownerEmail);
        return (await CreateOrganizationAsync(owner, slug), owner);
    }

    /// <summary>Signs a user up and has the owner add them with the given role; returns their token.</summary>
    private async Task<string> JoinAsync(Guid organizationId, string ownerToken, string email, string role)
    {
        var token = await _api.SignUpAsync(email);
        await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Organizations}/{organizationId}/members", ownerToken, new { email, role });
        return token;
    }

    private async Task<Guid> UserIdAsync(string email)
    {
        await using var db = database.CreateDbContext();
        return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
    }

    /// <summary>Projects and tasks have no endpoints yet (#13, #14), so they are seeded directly.</summary>
    private async Task AssignTaskAsync(Guid organizationId, Guid assigneeId)
    {
        await using var db = database.CreateDbContext(organizationId);
        var membership = await db.Memberships.SingleAsync(m => m.UserId == assigneeId, Ct);
        var project = Project.Create(organizationId, "Website", null, assigneeId, DateTimeOffset.UtcNow);
        var task = TaskItem.Create(project, "Launch", null, TaskPriority.High, null, assigneeId, DateTimeOffset.UtcNow);
        task.AssignTo(membership, assigneeId, DateTimeOffset.UtcNow);
        db.AddRange(project, task);
        await db.SaveChangesAsync(Ct);
    }
}