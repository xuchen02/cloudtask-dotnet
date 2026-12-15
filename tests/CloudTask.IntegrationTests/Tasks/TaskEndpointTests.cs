using System.Net;
using System.Text.Json;

using CloudTask.Domain.ActivityLog;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.IntegrationTests.Tasks;

[Collection(DatabaseTestGroup.Name)]
public sealed class TaskEndpointTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private Guid _acme;
    private string _owner = null!;
    private string _admin = null!;
    private string _member = null!;
    private string _viewer = null!;
    private Guid _website;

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
        _website = await CreateProjectAsync("Website");
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Create_InAProject_StartsAsTodo_WithMediumPriorityByDefault()
    {
        using var response = await _api.SendAsync(HttpMethod.Post, $"{Org}/projects/{_website}/tasks", _member, new { title = "Write docs", dueDate = "2027-01-15" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var task = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        var id = task.GetProperty("id").GetGuid();

        Assert.Equal($"{Org}/tasks/{id}", response.Headers.Location?.ToString());
        Assert.Equal(_website, task.GetProperty("projectId").GetGuid());
        Assert.Equal("Todo", task.GetProperty("status").GetString());
        Assert.Equal("Medium", task.GetProperty("priority").GetString());
        Assert.Equal("2027-01-15", task.GetProperty("dueDate").GetString());
        Assert.Equal(JsonValueKind.Null, task.GetProperty("assigneeId").ValueKind);
        Assert.Single(await ActivityAsync(id), a => a.Action == ActivityAction.Created);

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"{Org}/projects/{_website}/tasks", _viewer, new { title = "Nope" });
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{Org}/projects/{Guid.NewGuid()}/tasks", _member, new { title = "Nope" });
        var emptyTitle = await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"{Org}/projects/{_website}/tasks", _member, new { title = "" });
        Assert.True(emptyTitle.GetProperty("errors").TryGetProperty("title", out _));
        await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Post, $"{Org}/projects/{_website}/tasks", _member, new { title = "Ok", priority = "Urgent" });
    }

    [Fact]
    public async Task Status_FollowsTheLifecycle_AndRejectsInvalidMoves()
    {
        var id = await CreateTaskAsync("Ship v1");

        foreach (var status in new[] { "InProgress", "InReview", "Done" })
        {
            var moved = await PatchAsync(HttpStatusCode.OK, id, _member, new { status });
            Assert.Equal(status, moved.GetProperty("status").GetString());
        }

        var invalid = await PatchAsync(HttpStatusCode.BadRequest, id, _member, new { status = "Todo" }); // Done → Todo is not allowed
        Assert.Contains("InProgress", invalid.GetProperty("detail").GetString(), StringComparison.Ordinal); // tells what is allowed

        await PatchAsync(HttpStatusCode.OK, id, _member, new { status = "InProgress" }); // reopen
        await PatchAsync(HttpStatusCode.OK, id, _member, new { status = "Cancelled" });
        await PatchAsync(HttpStatusCode.BadRequest, id, _member, new { status = "InProgress" }); // terminal
        await PatchAsync(HttpStatusCode.BadRequest, id, _member, new { title = "Still editable?" });

        var moves = (await ActivityAsync(id)).Where(a => a.Action == ActivityAction.StatusChanged).Select(a => a.Changes.Single().NewValue);
        Assert.Equal(["InProgress", "InReview", "Done", "InProgress", "Cancelled"], moves);
        await PatchAsync(HttpStatusCode.Forbidden, id, _viewer, new { status = "Todo" });
    }

    [Fact]
    public async Task Patch_ChangesOnlyTheFieldsSent_AndNullClears()
    {
        var created = await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects/{_website}/tasks", _member,
            new { title = "Write docs", description = "API reference", priority = "Low", dueDate = "2027-01-15" });
        var id = created.GetProperty("id").GetGuid();

        var raised = await PatchAsync(HttpStatusCode.OK, id, _member, new { priority = "High" });
        Assert.Equal(("Write docs", "API reference", "High", "2027-01-15"), Details(raised));

        var cleared = await PatchAsync(HttpStatusCode.OK, id, _member, new { dueDate = (string?)null, description = (string?)null });
        Assert.Equal(("Write docs", null, "High", null), Details(cleared));

        await PatchAsync(HttpStatusCode.OK, id, _member, new { }); // nothing sent, nothing changes
        var updates = (await ActivityAsync(id)).Where(a => a.Action == ActivityAction.Updated).ToList();
        Assert.Equal(2, updates.Count);
        Assert.Contains(updates, u => u.Changes.Contains(new FieldChange("Priority", "Low", "High")));
        Assert.Contains(updates, u => u.Changes.Contains(new FieldChange("DueDate", "2027-01-15", null)));

        var emptyTitle = await PatchAsync(HttpStatusCode.BadRequest, id, _member, new { title = "" });
        Assert.True(emptyTitle.GetProperty("errors").TryGetProperty("title", out _));
        await PatchAsync(HttpStatusCode.BadRequest, id, _member, new { priority = "Urgent" });
        await PatchAsync(HttpStatusCode.BadRequest, id, _member, new { title = (string?)null });
    }

    [Fact]
    public async Task Patch_WithAMisspelledField_Is400_InsteadOfSilentlyChangingNothing()
    {
        var id = await CreateTaskAsync("Write docs");

        await PatchAsync(HttpStatusCode.BadRequest, id, _member, new { titel = "Typo" });

        var task = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks/{id}", _viewer);
        Assert.Equal("Write docs", task.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Patch_CanEditAndCancelInOneRequest()
    {
        var id = await CreateTaskAsync("Old idea");

        var task = await PatchAsync(HttpStatusCode.OK, id, _member, new { title = "Old idea (dropped)", status = "Cancelled" });

        Assert.Equal(("Old idea (dropped)", "Cancelled"), (task.GetProperty("title").GetString(), task.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Delete_IsForAdmins_AndKeepsTheHistory()
    {
        var id = await CreateTaskAsync("Temporary");

        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"{Org}/tasks/{id}", _member);
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"{Org}/tasks/{id}", _admin);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Org}/tasks/{id}", _admin);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Delete, $"{Org}/tasks/{id}", _admin);

        var history = await ActivityAsync(id);
        Assert.Equal([ActivityAction.Created, ActivityAction.Deleted], history.OrderBy(a => a.OccurredAt).Select(a => a.Action));
        Assert.Equal(await UserIdAsync("ada@example.com"), history.Single(a => a.Action == ActivityAction.Deleted).ActorId);
    }

    [Fact]
    public async Task TasksOfAnArchivedProject_AreReadOnly()
    {
        var id = await CreateTaskAsync("Frozen");
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Post, $"{Org}/projects/{_website}/archive", _admin);

        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks/{id}", _viewer);
        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Post, $"{Org}/projects/{_website}/tasks", _member, new { title = "New" });
        await PatchAsync(HttpStatusCode.Conflict, id, _member, new { status = "InProgress" });
        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Delete, $"{Org}/tasks/{id}", _admin);
    }

    [Fact]
    public async Task List_FiltersByProject_AndPaginates()
    {
        var mobile = await CreateProjectAsync("Mobile");
        for (var i = 1; i <= 3; i++)
        {
            await CreateTaskAsync($"Web {i}");
        }

        await CreateTaskAsync("App 1", mobile);

        var all = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks", _viewer);
        var web = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks?projectId={_website}&pageSize=2", _viewer);
        var webPage2 = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks?projectId={_website}&pageSize=2&page=2", _viewer);

        Assert.Equal(4, all.GetProperty("totalCount").GetInt32());
        Assert.Equal((3, 2), (web.GetProperty("totalCount").GetInt32(), web.GetProperty("totalPages").GetInt32()));
        var titles = Titles(web).Concat(Titles(webPage2)).ToList();
        Assert.Equal(["Web 1", "Web 2", "Web 3"], titles.Order());
        Assert.Equal(3, titles.Distinct().Count());
        await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Get, $"{Org}/tasks?pageSize=0", _viewer);
    }

    [Fact]
    public async Task AnotherOrganizationsTasks_AreInvisible_EvenThroughTheirOwnOrganization()
    {
        var id = await CreateTaskAsync("Acme secret");
        var (globex, gus) = await _api.CreateOrganizationAsync("gus@example.com", "globex");
        var viaGlobex = $"/api/v1/organizations/{globex}";

        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{viaGlobex}/tasks/{id}", gus);
        await _api.PatchTaskAsync(HttpStatusCode.NotFound, $"{viaGlobex}/tasks/{id}", gus, new { title = "Stolen" });
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Delete, $"{viaGlobex}/tasks/{id}", gus);
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"{viaGlobex}/projects/{_website}/tasks", gus, new { title = "Planted" });
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"{Org}/tasks/{id}", gus);
        var globexTasks = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{viaGlobex}/tasks?projectId={_website}", gus);
        Assert.Equal(0, globexTasks.GetProperty("totalCount").GetInt32());

        var acmeTasks = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks", _viewer);
        Assert.Equal(["Acme secret"], Titles(acmeTasks));
    }

    private static (string?, string?, string?, string?) Details(JsonElement task) => (
        task.GetProperty("title").GetString(), task.GetProperty("description").GetString(),
        task.GetProperty("priority").GetString(), task.GetProperty("dueDate").GetString());

    private static IEnumerable<string> Titles(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("title").GetString()!);

    private Task<JsonElement> PatchAsync(HttpStatusCode expected, Guid taskId, string token, object body) =>
        _api.PatchTaskAsync(expected, $"{Org}/tasks/{taskId}", token, body);

    private async Task<Guid> CreateProjectAsync(string name) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects", _member, new { name })).GetProperty("id").GetGuid();

    private async Task<Guid> CreateTaskAsync(string title, Guid? projectId = null) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects/{projectId ?? _website}/tasks", _member, new { title }))
            .GetProperty("id").GetGuid();

    private async Task<Guid> UserIdAsync(string email)
    {
        await using var db = database.CreateDbContext();
        return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
    }

    private async Task<List<ActivityEntry>> ActivityAsync(Guid taskId)
    {
        await using var db = database.CreateDbContext(_acme);
        return await db.ActivityEntries.Where(a => a.EntityId == taskId).OrderBy(a => a.OccurredAt).ToListAsync(Ct);
    }
}