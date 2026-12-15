using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

using CloudTask.Api.Auth;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Tenancy;

/// <summary>
/// #24 / FR-11: Globex's Owner (the strongest role an attacker can have) attacks Acme through
/// every organization endpoint the API maps. Driven by the real endpoint list: an endpoint added
/// later fails <see cref="TheSuite_CoversEveryOrganizationEndpoint"/> until it is attacked here too.
/// </summary>
[Collection(DatabaseTestGroup.Name)]
public sealed partial class CrossTenantAccessTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private const string OrgRoute = $"/api/v1/organizations/{{{OrganizationPolicies.RouteParameter}:guid}}";

    /// <summary>
    /// A valid body for every organization endpoint, so a 404 can never be a 400 in disguise.
    /// Keyed by method and route below the organization.
    /// </summary>
    private static readonly Dictionary<string, Func<CrossTenantAccessTests, object?>> Requests = new()
    {
        ["GET /"] = _ => null,
        ["PATCH /"] = _ => new { name = "Hacked" },
        ["DELETE /"] = _ => null,
        ["GET /members/"] = _ => null,
        ["POST /members/"] = _ => new { email = "gus@example.com", role = "Admin" },
        ["PATCH /members/{userId:guid}"] = _ => new { role = "Viewer" },
        ["DELETE /members/{userId:guid}"] = _ => null,
        ["GET /projects/"] = _ => null,
        ["POST /projects/"] = _ => new { name = "Planted" },
        ["GET /projects/{projectId:guid}"] = _ => null,
        ["PATCH /projects/{projectId:guid}"] = _ => new { name = "Hacked" },
        ["POST /projects/{projectId:guid}/archive"] = _ => null,
        ["GET /tasks/"] = _ => null,
        ["POST /projects/{projectId:guid}/tasks"] = _ => new { title = "Planted" },
        ["GET /tasks/{taskId:guid}"] = _ => null,
        ["PATCH /tasks/{taskId:guid}"] = _ => new { title = "Hacked" },
        ["PUT /tasks/{taskId:guid}/assignee"] = t => new { userId = t._gusId },
        ["DELETE /tasks/{taskId:guid}"] = _ => null,
        ["GET /activity"] = _ => null,
        ["GET /projects/{projectId:guid}/activity"] = _ => null,
        ["GET /tasks/{taskId:guid}/activity"] = _ => null,
    };

    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private Guid _acme;
    private Guid _globex;
    private string _ana = null!;
    private string _gus = null!;
    private Guid _gusId;
    private Dictionary<string, Guid> _acmeIds = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _http = _factory.CreateClient();
        _api = new ApiTestClient(_http);

        // Acme: the victim, with a member, a project and an assigned task (so it has history).
        (_acme, _ana) = await _api.CreateOrganizationAsync("ana@example.com", "acme");
        var max = await _api.JoinAsync(_acme, _ana, "max@example.com", "Member");
        var acmeProject = await CreateAsync($"/api/v1/organizations/{_acme}/projects", _ana, new { name = "Website" });
        var acmeTask = await CreateAsync($"/api/v1/organizations/{_acme}/projects/{acmeProject}/tasks", _ana, new { title = "Acme secret" });
        var maxId = await UserIdAsync(max);
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"/api/v1/organizations/{_acme}/tasks/{acmeTask}/assignee", _ana, new { userId = maxId });
        _acmeIds = new() { ["projectId"] = acmeProject, ["taskId"] = acmeTask, ["userId"] = maxId };

        // Globex: the attacker's own organization, not empty, so "not found" cannot mean "nothing here".
        (_globex, _gus) = await _api.CreateOrganizationAsync("gus@example.com", "globex");
        _gusId = await UserIdAsync(_gus);
        var globexProject = await CreateAsync($"/api/v1/organizations/{_globex}/projects", _gus, new { name = "Globex site" });
        await CreateAsync($"/api/v1/organizations/{_globex}/projects/{globexProject}/tasks", _gus, new { title = "Globex task" });
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public void TheSuite_CoversEveryOrganizationEndpoint()
    {
        var mapped = OrganizationEndpoints(_factory).ToHashSet();

        Assert.True(mapped.SetEquals(Requests.Keys),
            $"Not attacked here: [{string.Join(", ", mapped.Except(Requests.Keys))}]. No longer mapped: [{string.Join(", ", Requests.Keys.Except(mapped))}].");
    }

    [Fact]
    public async Task AnOutsider_Gets404_OnEveryEndpointOfAnotherOrganization_AndNothingChanges()
    {
        var before = await SnapshotAsync(_acme);
        var failures = new List<string>();

        foreach (var (key, body) in Requests)
        {
            var (method, route) = Split(key);
            var attack = await SendAsync(method, Fill(route, _acme, _acmeIds), body(this));
            var unknown = await SendAsync(method, Fill(route, Guid.CreateVersion7(), RandomIds()), body(this));

            Check(failures, key, attack, unknown);
        }

        Assert.Empty(failures);
        Assert.Equal(before, await SnapshotAsync(_acme));
    }

    [Fact]
    public async Task AnotherOrganizationsIds_UsedThroughTheirOwnOrganization_Are404_LikeIdsThatDoNotExist()
    {
        var before = await SnapshotAsync(_acme);
        var failures = new List<string>();
        var smuggling = Requests.Where(r => r.Key.Contains("Id:guid}", StringComparison.Ordinal)).ToList();

        foreach (var (key, body) in smuggling)
        {
            var (method, route) = Split(key);
            var attack = await SendAsync(method, Fill(route, _globex, _acmeIds), body(this));
            var unknown = await SendAsync(method, Fill(route, _globex, RandomIds()), body(this));

            Check(failures, key, attack, unknown);
        }

        Assert.Empty(failures);
        Assert.Equal(11, smuggling.Count);
        Assert.Equal(before, await SnapshotAsync(_acme));
    }

    [Fact]
    public async Task AnotherOrganizationsIds_InFiltersAndBodies_FindNothing_AndChangeNothing()
    {
        var before = await SnapshotAsync(_acme);
        var globex = $"/api/v1/organizations/{_globex}";

        var filtered = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get,
            $"{globex}/tasks?projectId={_acmeIds["projectId"]}&assigneeId={_acmeIds["userId"]}", _gus);
        Assert.Equal(0, filtered.GetProperty("totalCount").GetInt32());

        var history = await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{globex}/activity?pageSize=100", _gus);
        Assert.DoesNotContain(history.GetProperty("items").EnumerateArray(), e =>
            _acmeIds.ContainsValue(e.GetProperty("entityId").GetGuid()));

        // Assigning Globex's own task to an Acme member: same answer as for a user that does not exist.
        var globexTask = (await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{globex}/tasks", _gus))
            .GetProperty("items")[0].GetProperty("id").GetGuid();
        var acmeMember = await SendAsync("PUT", $"{globex}/tasks/{globexTask}/assignee", new { userId = _acmeIds["userId"] });
        var nobody = await SendAsync("PUT", $"{globex}/tasks/{globexTask}/assignee", new { userId = Guid.CreateVersion7() });
        Assert.Equal(HttpStatusCode.BadRequest, acmeMember.Status);
        Assert.Equal(nobody with { TraceId = null }, acmeMember with { TraceId = null });

        Assert.Equal(before, await SnapshotAsync(_acme));
    }

    /// <summary>A 404, and indistinguishable from the same request for something that does not exist.</summary>
    private static void Check(List<string> failures, string key, Answer attack, Answer unknown)
    {
        if (attack.Status != HttpStatusCode.NotFound)
        {
            failures.Add($"{key}: {(int)attack.Status} instead of 404 ({attack.Body})");
        }
        else if (attack with { TraceId = null } != unknown with { TraceId = null })
        {
            failures.Add($"{key}: differs from an unknown id. Attack: {attack.Body} / unknown: {unknown.Body}");
        }
    }

    private async Task<Answer> SendAsync(string method, string path, object? body)
    {
        // Any version: a PATCH must be refused for not finding the task, never for a version check.
        var ifMatch = method == "PATCH" ? "\"1\"" : null;
        using var response = await _api.SendAsync(new HttpMethod(method), path, _gus, body, ifMatch);
        var text = await response.Content.ReadAsStringAsync(Ct);
        string? traceId = null;
        string? shape = text;
        if (text.StartsWith('{'))
        {
            var json = JsonDocument.Parse(text).RootElement;
            traceId = json.TryGetProperty("traceId", out var id) ? id.GetString() : null;
            shape = $"{json.GetProperty("status")} {json.GetProperty("title")} {(json.TryGetProperty("detail", out var d) ? d.GetString() : null)}";
        }

        return new Answer(response.StatusCode, response.Content.Headers.ContentType?.MediaType, shape, traceId);
    }

    private static IEnumerable<string> OrganizationEndpoints(CloudTaskApiFactory factory) =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith(OrgRoute, StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => $"{method} {e.RoutePattern.RawText![OrgRoute.Length..]}"));

    private static (string Method, string Route) Split(string key) => (key[..key.IndexOf(' ', StringComparison.Ordinal)], key[(key.IndexOf(' ', StringComparison.Ordinal) + 1)..]);

    /// <summary>Puts real ids into a route; an unknown parameter is a test bug and throws.</summary>
    private static string Fill(string route, Guid organizationId, Dictionary<string, Guid> ids) =>
        $"/api/v1/organizations/{organizationId}" + RouteParameter().Replace(route, m =>
            ids.TryGetValue(m.Groups[1].Value, out var id) ? id.ToString() : throw new InvalidOperationException($"No id for {m.Value}."));

    private static Dictionary<string, Guid> RandomIds() =>
        new() { ["projectId"] = Guid.CreateVersion7(), ["taskId"] = Guid.CreateVersion7(), ["userId"] = Guid.CreateVersion7() };

    /// <summary>
    /// Every row Acme owns, with its row version (xmin), read past the tenant filter: any insert,
    /// update or delete by the attacker, even one the API would never show, changes it.
    /// </summary>
    private async Task<List<string>> SnapshotAsync(Guid organizationId)
    {
        await using var db = database.CreateDbContext();
        return await db.Database.SqlQuery<string>($"""
            SELECT 'organization ' || id || ' ' || xmin::text AS "Value" FROM organizations WHERE id = {organizationId}
            UNION ALL SELECT 'membership ' || user_id || ' ' || role || ' ' || xmin::text FROM memberships WHERE organization_id = {organizationId}
            UNION ALL SELECT 'project ' || id || ' ' || xmin::text FROM projects WHERE organization_id = {organizationId}
            UNION ALL SELECT 'task ' || id || ' ' || xmin::text FROM tasks WHERE organization_id = {organizationId}
            UNION ALL SELECT 'activity ' || id || ' ' || xmin::text FROM activity_entries WHERE organization_id = {organizationId}
            ORDER BY 1
            """).ToListAsync(Ct);
    }

    private async Task<Guid> CreateAsync(string path, string token, object body) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, path, token, body)).GetProperty("id").GetGuid();

    private async Task<Guid> UserIdAsync(string token) =>
        (await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/v1/users/me", token)).GetProperty("id").GetGuid();

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}")]
    private static partial Regex RouteParameter();

    private sealed record Answer(HttpStatusCode Status, string? ContentType, string? Body, string? TraceId);
}