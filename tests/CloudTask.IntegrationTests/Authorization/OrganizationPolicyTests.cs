using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using CloudTask.IntegrationTests.Infrastructure;

namespace CloudTask.IntegrationTests.Authorization;

/// <summary>
/// #22: the role policies run in the authorization middleware, so who may call an endpoint is
/// decided before the body is read or validated, and a forbidden caller learns nothing about it.
/// </summary>
[Collection(DatabaseTestGroup.Name)]
public sealed class OrganizationPolicyTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private Guid _acme;
    private Guid _globex;
    private string _owner = null!;
    private string _member = null!;
    private string _viewer = null!;
    private string _outsider = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _http = _factory.CreateClient();
        _api = new ApiTestClient(_http);

        (_acme, _owner) = await _api.CreateOrganizationAsync("ana@example.com", "acme");
        _member = await _api.JoinAsync(_acme, _owner, "max@example.com", "Member");
        _viewer = await _api.JoinAsync(_acme, _owner, "vera@example.com", "Viewer");
        (_globex, _outsider) = await _api.CreateOrganizationAsync("otto@example.com", "globex");
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task AnInsufficientRole_Is403_EvenWhenTheBodyIsInvalid()
    {
        // Before #22 the role was checked in the handler, after validation, so a Viewer got 400
        // with the validation errors of an endpoint they may not use at all.
        var problem = await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/organizations/{_acme}/projects", _viewer, new { name = "" });

        Assert.Equal(403, problem.GetProperty("status").GetInt32());
        Assert.False(problem.TryGetProperty("errors", out _));
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task AnInsufficientRole_Is403_EvenWhenTheBodyIsNotJson()
    {
        using var response = await PostRawAsync($"/api/v1/organizations/{_acme}/projects", _viewer, "{ \"name\": ");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ANonMember_GetsTheSame404_AsForAnOrganizationThatDoesNotExist()
    {
        var foreign = await ProblemAsync(HttpMethod.Get, $"/api/v1/organizations/{_acme}", _outsider);
        var missing = await ProblemAsync(HttpMethod.Get, $"/api/v1/organizations/{Guid.CreateVersion7()}", _outsider);

        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal(missing.Status, foreign.Status);
        Assert.Equal(missing.ContentType, foreign.ContentType);
        Assert.Equal(missing.Title, foreign.Title);
        Assert.Equal("application/problem+json", foreign.ContentType);
    }

    [Fact]
    public async Task ANonMember_Is404_BeforeTheBodyIsValidatedOrTheRoleIsCompared()
    {
        // Even the Owner of another organization: membership comes first, roles are per organization.
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Post, $"/api/v1/organizations/{_acme}/projects", _outsider, new { name = "" });
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Delete, $"/api/v1/organizations/{_acme}", _outsider);

        using var response = await PostRawAsync($"/api/v1/organizations/{_acme}/projects", _outsider, "not json");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RolesAreEvaluatedPerOrganization_NotPerUser()
    {
        // Otto owns Globex. Ana adds him to Acme as a Viewer: he must not carry his Owner role across.
        await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/v1/organizations/{_acme}/members", _owner, new { email = "otto@example.com", role = "Viewer" });

        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/v1/organizations/{_acme}", _outsider);
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, $"/api/v1/organizations/{_acme}/projects", _outsider, new { name = "Nope" });
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"/api/v1/organizations/{_acme}", _outsider);
        await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/v1/organizations/{_globex}/projects", _outsider, new { name = "Mine" });
    }

    [Fact]
    public async Task EachMinimumRole_LetsThatRoleIn_AndKeepsTheRoleBelowOut()
    {
        var projects = $"/api/v1/organizations/{_acme}/projects";
        var project = await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, projects, _member, new { name = "Website" });
        var archive = $"{projects}/{project.GetProperty("id").GetGuid()}/archive";
        var admin = await _api.JoinAsync(_acme, _owner, "ada@example.com", "Admin");

        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, projects, _viewer);           // Viewer
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Post, archive, _member);    // Admin
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Post, archive, admin);
        await _api.ExpectAsync(HttpStatusCode.Forbidden, HttpMethod.Delete, $"/api/v1/organizations/{_acme}", admin); // Owner
        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/v1/organizations/{_acme}", _owner);
    }

    [Fact]
    public async Task ARemovedMember_LosesAccess_OnTheirNextRequest()
    {
        var max = (await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, "/api/v1/users/me", _member)).GetProperty("id").GetGuid();
        await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"/api/v1/organizations/{_acme}/projects", _member);

        await _api.ExpectAsync(HttpStatusCode.NoContent, HttpMethod.Delete, $"/api/v1/organizations/{_acme}/members/{max}", _owner);

        // Same, still valid access token: the policy reads the membership on every request.
        await _api.ExpectAsync(HttpStatusCode.NotFound, HttpMethod.Get, $"/api/v1/organizations/{_acme}/projects", _member);
    }

    private async Task<HttpResponseMessage> PostRawAsync(string path, string token, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _http.SendAsync(request, Ct);
    }

    private async Task<(HttpStatusCode Status, string? ContentType, string? Title)> ProblemAsync(HttpMethod method, string path, string token)
    {
        using var response = await _api.SendAsync(method, path, token);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var title = text.Length == 0 ? null : JsonDocument.Parse(text).RootElement.GetProperty("title").GetString();
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, title);
    }
}