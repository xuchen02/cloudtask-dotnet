using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using CloudTask.Application.Common;
using CloudTask.Application.Tasks;
using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;
using CloudTask.Infrastructure.Persistence;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Tasks;

/// <summary>Optimistic concurrency for tasks (NFR-5): version, ETag and If-Match.</summary>
[Collection(DatabaseTestGroup.Name)]
public sealed class TaskConcurrencyTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private Guid _acme;
    private string _max = null!;
    private string _ada = null!;
    private Guid _task;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string TaskPath => $"/api/v1/organizations/{_acme}/tasks/{_task}";

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _http = _factory.CreateClient();
        _api = new ApiTestClient(_http);

        string owner;
        (_acme, owner) = await _api.CreateOrganizationAsync("ana@example.com", "acme");
        _max = await _api.JoinAsync(_acme, owner, "max@example.com", "Member");
        _ada = await _api.JoinAsync(_acme, owner, "ada@example.com", "Member");
        var project = (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/v1/organizations/{_acme}/projects", _max, new { name = "Website" }))
            .GetProperty("id").GetGuid();
        _task = (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/v1/organizations/{_acme}/projects/{project}/tasks", _max, new { title = "Write docs" }))
            .GetProperty("id").GetGuid();
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Version_IsInTheBodyAndTheETag_AndChangesOnEveryUpdate()
    {
        var (v1, etag1) = await ReadAsync(_max);
        Assert.Equal($"\"{v1}\"", etag1);

        using var patched = await _api.SendAsync(HttpMethod.Patch, TaskPath, _max, new { priority = "High" }, etag1);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        var v2 = (await patched.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("version").GetString();
        Assert.NotEqual(v1, v2);
        Assert.Equal($"\"{v2}\"", patched.Headers.ETag?.Tag);

        // The list shows the same version, and assigning the task changes it again.
        var listed = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/v1/organizations/{_acme}/tasks", _max);
        Assert.Equal(v2, listed.GetProperty("items")[0].GetProperty("version").GetString());
        var assigned = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"{TaskPath}/assignee", _max, new { userId = (Guid?)null, });
        Assert.Equal(v2, assigned.GetProperty("version").GetString()); // unassigning an unassigned task changes nothing
    }

    [Fact]
    public async Task SecondWriterWithAStaleVersion_Gets409_AndCannotOverwrite()
    {
        var (_, seenByMax) = await ReadAsync(_max);
        var (_, seenByAda) = await ReadAsync(_ada); // both read the same version

        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, TaskPath, _max, new { title = "Write API docs" }, seenByMax);
        var conflict = await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Patch, TaskPath, _ada, new { title = "Write user docs" }, seenByAda);

        Assert.Contains("changed by someone else", conflict.GetProperty("detail").GetString(), StringComparison.Ordinal);
        var current = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, TaskPath, _ada);
        Assert.Equal("Write API docs", current.GetProperty("title").GetString());

        // Ada reloads and retries with the new version: accepted.
        var (_, fresh) = await ReadAsync(_ada);
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, TaskPath, _ada, new { title = "Write user docs" }, fresh);
    }

    [Fact]
    public async Task StaleVersion_Is409_EvenWhenTheBodyWouldChangeNothing()
    {
        var (_, stale) = await ReadAsync(_max);
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, TaskPath, _max, new { priority = "Low" }, stale);

        await _api.ExpectAsync(HttpStatusCode.Conflict, HttpMethod.Patch, TaskPath, _max, new { }, stale);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.PreconditionRequired)]
    [InlineData("", HttpStatusCode.PreconditionRequired)]
    [InlineData("\"abc\"", HttpStatusCode.BadRequest)]
    [InlineData("*", HttpStatusCode.BadRequest)]
    [InlineData("\"4294967296\"", HttpStatusCode.BadRequest)] // does not fit xmin (32 bits)
    public async Task MissingOrMalformedIfMatch_IsRejected_AndNothingChanges(string? ifMatch, HttpStatusCode expected)
    {
        var problem = await _api.ExpectAsync(expected, HttpMethod.Patch, TaskPath, _max, new { title = "Sneaky" }, ifMatch);

        Assert.Equal((int)expected, problem.GetProperty("status").GetInt32());
        var current = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, TaskPath, _max);
        Assert.Equal("Write docs", current.GetProperty("title").GetString());
    }

    [Fact]
    public async Task BareVersionWithoutQuotes_IsAccepted()
    {
        var (version, _) = await ReadAsync(_max);

        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, TaskPath, _max, new { priority = "High" }, version);
    }

    [Fact]
    public async Task ChangeBetweenTheVersionCheckAndTheWrite_IsStill409()
    {
        // HTTP requests in a test rarely interleave, so this forces the race: our request has read
        // the task (and checks If-Match against what it read) when another request updates it.
        var (version, _) = await ReadAsync(_max);
        await using var scope = _factory.Services.CreateAsyncScope();
        var maxId = await UserIdAsync("max@example.com");
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(_acme, maxId, Role.Member);

        var ourContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await ourContext.Tasks.SingleAsync(t => t.Id == _task, Ct); // read: now tracked with the old version

        await using (var otherRequest = database.CreateDbContext(_acme))
        {
            var task = await otherRequest.Tasks.SingleAsync(t => t.Id == _task, Ct);
            task.UpdateDetails("Changed meanwhile", null, task.Priority, null, maxId, DateTimeOffset.UtcNow);
            await otherRequest.SaveChangesAsync(Ct); // xmin changes
        }

        var handler = scope.ServiceProvider.GetRequiredService<UpdateTaskHandler>();
        var request = new UpdateTaskRequest(new PatchField<string>("Ours"), default, default, default, default);
        var exception = await Assert.ThrowsAsync<ConflictException>(() => handler.HandleAsync(_task, request, version, Ct));

        Assert.IsType<DbUpdateConcurrencyException>(exception.InnerException);
        var current = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, TaskPath, _max);
        Assert.Equal("Changed meanwhile", current.GetProperty("title").GetString());
    }

    [Fact]
    public async Task OtherOrganizations_Get404_BeforeAnyVersionCheck()
    {
        var (globex, gus) = await _api.CreateOrganizationAsync("gus@example.com", "globex");

        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Patch, $"/api/v1/organizations/{globex}/tasks/{_task}", gus, new { title = "x" });
    }

    private async Task<(string Version, string ETag)> ReadAsync(string token)
    {
        using var response = await _api.SendAsync(HttpMethod.Get, TaskPath, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var version = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("version").GetString()!;
        return (version, response.Headers.ETag!.Tag);
    }

    private async Task<Guid> UserIdAsync(string email)
    {
        await using var db = database.CreateDbContext();
        return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
    }
}