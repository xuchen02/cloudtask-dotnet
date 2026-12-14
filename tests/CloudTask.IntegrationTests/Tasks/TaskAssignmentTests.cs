using System.Net;
using System.Text.Json;

using CloudTask.Domain.ActivityLog;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.IntegrationTests.Tasks;

[Collection(DatabaseTestGroup.Name)]
public sealed class TaskAssignmentTests(PostgresDatabaseFixture database) : IAsyncLifetime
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
    public async Task Assign_Reassign_AndUnassign_AreRecordedInTheHistory()
    {
        var task = await CreateTaskAsync("Write docs");
        var max = await UserIdAsync("max@example.com");
        var vera = await UserIdAsync("vera@example.com");

        var assigned = await AssignAsync(HttpStatusCode.OK, task, _member, new { userId = max });
        Assert.Equal(max, assigned.GetProperty("assigneeId").GetGuid());

        await AssignAsync(HttpStatusCode.OK, task, _member, new { userId = max }); // same assignee: no-op
        await AssignAsync(HttpStatusCode.OK, task, _member, new { userId = vera }); // viewers are members too
        var unassigned = await AssignAsync(HttpStatusCode.OK, task, _member, new { userId = (Guid?)null });
        Assert.Equal(JsonValueKind.Null, unassigned.GetProperty("assigneeId").ValueKind);
        await AssignAsync(HttpStatusCode.OK, task, _member, new { userId = (Guid?)null }); // already unassigned: no-op

        var history = (await ActivityAsync(task)).Where(a => a.Action != ActivityAction.Created).ToList();
        Assert.Equal([ActivityAction.Assigned, ActivityAction.Assigned, ActivityAction.Unassigned], history.Select(a => a.Action));
        Assert.Equal(new FieldChange("AssigneeId", max.ToString(), vera.ToString()), history[1].Changes.Single());
        Assert.Equal(new FieldChange("AssigneeId", vera.ToString(), null), history[2].Changes.Single());
    }

    [Fact]
    public async Task Viewers_CannotAssign()
    {
        var task = await CreateTaskAsync("Write docs");

        await AssignAsync(HttpStatusCode.Forbidden, task, _viewer, new { userId = await UserIdAsync("vera@example.com") });
    }

    [Fact]
    public async Task OutsidersAndUnknownUsers_GetTheSame400_AndNothingChanges()
    {
        var task = await CreateTaskAsync("Write docs");
        await _api.CreateOrganizationAsync("gus@example.com", "globex");
        var gus = await UserIdAsync("gus@example.com"); // a real user, but a member of Globex only

        var outsider = await AssignAsync(HttpStatusCode.BadRequest, task, _member, new { userId = gus });
        var unknown = await AssignAsync(HttpStatusCode.BadRequest, task, _member, new { userId = Guid.NewGuid() });

        Assert.Equal(outsider.GetProperty("detail").GetString(), unknown.GetProperty("detail").GetString());
        var current = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks/{task}", _viewer);
        Assert.Equal(JsonValueKind.Null, current.GetProperty("assigneeId").ValueKind);
    }

    [Fact]
    public async Task Body_MustSayWhoOrNull()
    {
        var task = await CreateTaskAsync("Write docs");

        var missing = await AssignAsync(HttpStatusCode.BadRequest, task, _member, new { });
        Assert.True(missing.GetProperty("errors").TryGetProperty("userId", out _));
        await AssignAsync(HttpStatusCode.BadRequest, task, _member, new { userId = "not-a-guid" });
    }

    [Fact]
    public async Task CancelledTasks_AndArchivedProjects_CannotBeReassigned()
    {
        var max = await UserIdAsync("max@example.com");
        var cancelled = await CreateTaskAsync("Dropped");
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{Org}/tasks/{cancelled}", _member, new { status = "Cancelled" });
        await AssignAsync(HttpStatusCode.BadRequest, cancelled, _member, new { userId = max });

        var frozen = await CreateTaskAsync("Frozen");
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Post, $"{Org}/projects/{_project}/archive", _admin);
        await AssignAsync(HttpStatusCode.Conflict, frozen, _member, new { userId = max });
    }

    [Fact]
    public async Task AnAssignedMember_CannotBeRemoved_UntilTheirTasksAreUnassigned()
    {
        var task = await CreateTaskAsync("Write docs");
        var max = await UserIdAsync("max@example.com");
        await AssignAsync(HttpStatusCode.OK, task, _admin, new { userId = max });

        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Delete, $"{Org}/members/{max}", _admin);
        await AssignAsync(HttpStatusCode.OK, task, _admin, new { userId = (Guid?)null });
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"{Org}/members/{max}", _admin);

        // Once removed, Max can no longer be assigned here.
        await AssignAsync(HttpStatusCode.BadRequest, task, _admin, new { userId = max });
    }

    [Fact]
    public async Task AnotherOrganizationsTask_IsNotFound()
    {
        var task = await CreateTaskAsync("Acme secret");
        var (globex, gusToken) = await _api.CreateOrganizationAsync("gus@example.com", "globex");
        var gus = await UserIdAsync("gus@example.com");

        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Put, $"/api/v1/organizations/{globex}/tasks/{task}/assignee", gusToken, new { userId = gus });

        var current = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks/{task}", _viewer);
        Assert.Equal(JsonValueKind.Null, current.GetProperty("assigneeId").ValueKind);
    }

    private Task<JsonElement> AssignAsync(HttpStatusCode expected, Guid taskId, string token, object body) =>
        _api.ExpectAsync(expected, HttpMethod.Put, $"{Org}/tasks/{taskId}/assignee", token, body);

    private async Task<Guid> CreateTaskAsync(string title) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects/{_project}/tasks", _member, new { title }))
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