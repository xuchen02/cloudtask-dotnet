using System.Net;

using CloudTask.Domain.ActivityLog;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.IntegrationTests.Projects;

[Collection(DatabaseTestGroup.Name)]
public sealed class ProjectEndpointTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private Guid _acme;
    private string _owner = null!;
    private string _admin = null!;
    private string _member = null!;
    private string _viewer = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Projects => $"/api/v1/organizations/{_acme}/projects";

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _http = _factory.CreateClient();
        _api = new ApiTestClient(_http);

        (_acme, _owner) = await _api.CreateOrganizationAsync("ana@example.com", "acme");
        _admin = await _api.JoinAsync(_acme, _owner, "ada@example.com", "Admin");
        _member = await _api.JoinAsync(_acme, _owner, "max@example.com", "Member");
        _viewer = await _api.JoinAsync(_acme, _owner, "vera@example.com", "Viewer");
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Create_ByAMember_Returns201_AndRecordsWhoCreatedIt()
    {
        var project = await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, Projects, _member, new { name = "Website", description = "Public site" });
        var id = project.GetProperty("id").GetGuid();

        Assert.Equal("Website", project.GetProperty("name").GetString());
        Assert.False(project.GetProperty("isArchived").GetBoolean());
        var max = await UserIdAsync("max@example.com");
        Assert.Equal(max, project.GetProperty("createdBy").GetGuid());

        var activity = Assert.Single(await ActivityAsync(id));
        Assert.Equal((ActivityAction.Created, max), (activity.Action, activity.ActorId));
    }

    [Fact]
    public async Task Viewers_CanRead_ButCannotCreateOrChange()
    {
        var id = await CreateAsync("Website");

        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, Projects, _viewer);
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Projects}/{id}", _viewer);
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, Projects, _viewer, new { name = "Nope" });
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Patch, $"{Projects}/{id}", _viewer, new { name = "Nope" });
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"{Projects}/{id}/archive", _viewer);
    }

    [Fact]
    public async Task Update_ChangesDetails_AndRecordsOldAndNewValues()
    {
        var id = await CreateAsync("Website");

        var updated = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{Projects}/{id}", _member, new { name = "Website v2", description = "Relaunch" });
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{Projects}/{id}", _member, new { name = "Website v2", description = "Relaunch" }); // no change

        Assert.Equal("Website v2", updated.GetProperty("name").GetString());
        var update = Assert.Single(await ActivityAsync(id), a => a.Action == ActivityAction.Updated); // the no-op wrote nothing
        Assert.Contains(new FieldChange("Name", "Website", "Website v2"), update.Changes);
        Assert.Contains(new FieldChange("Description", null, "Relaunch"), update.Changes);

        var invalid = await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Patch, $"{Projects}/{id}", _member, new { name = "" });
        Assert.True(invalid.GetProperty("errors").TryGetProperty("name", out _));
    }

    [Fact]
    public async Task Archive_IsForAdmins_Idempotent_FreezesTheProject_AndHidesItByDefault()
    {
        var id = await CreateAsync("Old site");
        await CreateAsync("New site");

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"{Projects}/{id}/archive", _member);
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Post, $"{Projects}/{id}/archive", _admin);
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Post, $"{Projects}/{id}/archive", _admin);

        Assert.Single(await ActivityAsync(id), a => a.Action == ActivityAction.Archived);
        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Patch, $"{Projects}/{id}", _member, new { name = "Revived" });

        var active = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, Projects, _member);
        var all = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Projects}?includeArchived=true", _member);
        Assert.Equal(["New site"], active.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Equal(2, all.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task List_PaginatesInAStableOrder()
    {
        foreach (var name in new[] { "Echo", "Alpha", "Delta", "Bravo", "Charlie" })
        {
            await CreateAsync(name);
        }

        var seen = new List<string>();
        for (var page = 1; page <= 3; page++)
        {
            var result = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Projects}?page={page}&pageSize=2", _viewer);
            Assert.Equal(5, result.GetProperty("totalCount").GetInt32());
            Assert.Equal(3, result.GetProperty("totalPages").GetInt32());
            seen.AddRange(result.GetProperty("items").EnumerateArray().Select(p => p.GetProperty("name").GetString()!));
        }

        Assert.Equal(["Alpha", "Bravo", "Charlie", "Delta", "Echo"], seen);

        var tooBig = await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Get, $"{Projects}?pageSize=101", _viewer);
        var zero = await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Get, $"{Projects}?page=0", _viewer);
        Assert.True(tooBig.GetProperty("errors").TryGetProperty("pageSize", out _));
        Assert.True(zero.GetProperty("errors").TryGetProperty("page", out _));
    }

    [Fact]
    public async Task AnotherOrganizationsProject_IsNotFound_EvenThroughTheirOwnOrganization()
    {
        var acmeProject = await CreateAsync("Secret roadmap");
        var (globex, gus) = await _api.CreateOrganizationAsync("gus@example.com", "globex");
        var viaGlobex = $"/api/v1/organizations/{globex}/projects/{acmeProject}";

        // Gus is Owner of Globex, so the tenant resolves, but the project belongs to Acme: invisible.
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, viaGlobex, gus);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Patch, viaGlobex, gus, new { name = "Stolen" });
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{viaGlobex}/archive", gus);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Projects}/{acmeProject}", gus);
        Assert.Equal(0, (await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/v1/organizations/{globex}/projects", gus)).GetProperty("totalCount").GetInt32());

        var unchanged = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Projects}/{acmeProject}", _viewer);
        Assert.Equal("Secret roadmap", unchanged.GetProperty("name").GetString());
        Assert.False(unchanged.GetProperty("isArchived").GetBoolean());
    }

    private async Task<Guid> CreateAsync(string name) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, Projects, _member, new { name })).GetProperty("id").GetGuid();

    private async Task<Guid> UserIdAsync(string email)
    {
        await using var db = database.CreateDbContext();
        return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
    }

    private async Task<List<ActivityEntry>> ActivityAsync(Guid projectId)
    {
        await using var db = database.CreateDbContext(_acme);
        return await db.ActivityEntries.Where(a => a.EntityId == projectId).ToListAsync(Ct);
    }
}