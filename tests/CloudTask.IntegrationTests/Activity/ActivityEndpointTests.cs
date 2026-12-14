using System.Net;
using System.Text.Json;

using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.IntegrationTests.Activity;

[Collection(DatabaseTestGroup.Name)]
public sealed class ActivityEndpointTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private Guid _acme;
    private string _owner = null!;
    private string _admin = null!;
    private string _member = null!;
    private string _viewer = null!;
    private Guid _project;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Org => $"/api/v1/organizations/{_acme}";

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
        _project = (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects", _member, new { name = "Website" }))
            .GetProperty("id").GetGuid();
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task TaskHistory_IsNewestFirst_WithActorAndOldAndNewValues()
    {
        var task = await CreateTaskAsync("Write docs");
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{Org}/tasks/{task}", _admin, new { priority = "High" });
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{Org}/tasks/{task}", _member, new { status = "InProgress" });

        var history = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks/{task}/activity", _viewer);
        var items = history.GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(3, history.GetProperty("totalCount").GetInt32());
        Assert.Equal(["StatusChanged", "Updated", "Created"], items.Select(i => i.GetProperty("action").GetString()));
        Assert.All(items, i => Assert.Equal("Task", i.GetProperty("entityType").GetString()));
        Assert.Equal(["max", "ada", "max"], items.Select(i => i.GetProperty("actor").GetProperty("displayName").GetString()));

        var change = items[0].GetProperty("changes").EnumerateArray().Single();
        Assert.Equal(("status", "Todo", "InProgress"), (Field(change), change.GetProperty("oldValue").GetString(), change.GetProperty("newValue").GetString()));
        Assert.Equal("Priority", items[1].GetProperty("changes")[0].GetProperty("field").GetString());
    }

    [Fact]
    public async Task ProjectHistory_IsSeparateFromItsTasks()
    {
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{Org}/projects/{_project}", _member, new { name = "Website v2" });
        await CreateTaskAsync("Not a project event");

        var history = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/projects/{_project}/activity", _viewer);

        Assert.Equal(["Updated", "Created"], Actions(history));
    }

    [Fact]
    public async Task DeletedTask_HistoryStaysReadable()
    {
        var task = await CreateTaskAsync("Temporary");
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"{Org}/tasks/{task}", _admin);

        var history = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks/{task}/activity", _viewer);

        Assert.Equal(["Deleted", "Created"], Actions(history));
        Assert.Equal("ada", history.GetProperty("items")[0].GetProperty("actor").GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task UnknownIds_AndTheWrongKindOfEntity_AreNotFound()
    {
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Org}/tasks/{Guid.NewGuid()}/activity", _viewer);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Org}/projects/{Guid.NewGuid()}/activity", _viewer);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Org}/tasks/{_project}/activity", _viewer); // a project id is not a task
    }

    [Fact]
    public async Task OrganizationFeed_FiltersByEntityType_AndPaginates()
    {
        for (var i = 1; i <= 3; i++)
        {
            await CreateTaskAsync($"Task {i}");
        }

        var all = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/activity", _viewer);
        var projects = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/activity?entityType=Project", _viewer);
        var tasks = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/activity?entityType=Task&pageSize=2", _viewer);
        var tasksPage2 = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/activity?entityType=Task&pageSize=2&page=2", _viewer);

        Assert.Equal(4, all.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, projects.GetProperty("totalCount").GetInt32());
        Assert.Equal((3, 2), (tasks.GetProperty("totalCount").GetInt32(), tasks.GetProperty("totalPages").GetInt32()));
        var ids = Ids(tasks).Concat(Ids(tasksPage2)).ToList();
        Assert.Equal(3, ids.Distinct().Count());

        await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Get, $"{Org}/activity?entityType=Bogus", _viewer);
        await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Get, $"{Org}/activity?pageSize=1000", _viewer);
    }

    [Fact]
    public async Task ActorsWhoLeft_StillAppearByName()
    {
        var task = await CreateTaskAsync("Written by Max");
        var max = await UserIdAsync("max@example.com");
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"{Org}/members/{max}", _admin);

        var history = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks/{task}/activity", _viewer);

        var actor = history.GetProperty("items")[0].GetProperty("actor");
        Assert.Equal((max, "max"), (actor.GetProperty("userId").GetGuid(), actor.GetProperty("displayName").GetString()));
    }

    [Fact]
    public async Task AnotherOrganizationsHistory_IsInvisible()
    {
        var task = await CreateTaskAsync("Acme secret");
        var (globex, gus) = await _api.CreateOrganizationAsync("gus@example.com", "globex");
        var viaGlobex = $"/api/v1/organizations/{globex}";

        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{viaGlobex}/tasks/{task}/activity", gus);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{viaGlobex}/projects/{_project}/activity", gus);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Org}/activity", gus);
        var feed = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{viaGlobex}/activity", gus);
        Assert.Equal(0, feed.GetProperty("totalCount").GetInt32());
    }

    private static string Field(JsonElement change) =>
        change.GetProperty("field").GetString()!.ToLowerInvariant();

    private static IEnumerable<string?> Actions(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("action").GetString());

    private static IEnumerable<Guid> Ids(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid());

    private async Task<Guid> CreateTaskAsync(string title) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects/{_project}/tasks", _member, new { title }))
            .GetProperty("id").GetGuid();

    private async Task<Guid> UserIdAsync(string email)
    {
        await using var db = database.CreateDbContext();
        return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
    }
}