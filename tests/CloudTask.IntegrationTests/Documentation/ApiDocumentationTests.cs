using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Documentation;

/// <summary>
/// The OpenAPI document must describe the API that actually runs: every endpoint, its parameters,
/// who may call it and the errors it can return. Checked against the real endpoint list, so a new
/// endpoint is covered automatically. No database needed.
/// </summary>
public sealed partial class ApiDocumentationTests(NoDatabaseApiFactory factory) : IClassFixture<NoDatabaseApiFactory>
{
    private static readonly string[] AnonymousOperations = ["POST /api/v1/auth/register", "POST /api/v1/auth/login", "POST /api/v1/auth/refresh"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Document_IsServedWithoutAToken_AsOpenApi31()
    {
        var document = await GetDocumentAsync();

        Assert.StartsWith("3.1.", document.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        Assert.Equal("CloudTask API", document.GetProperty("info").GetProperty("title").GetString());
    }

    [Fact]
    public async Task EveryApiEndpoint_IsDocumented_AndNothingElse()
    {
        var running = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => $"{m} {Normalize(e.RoutePattern.RawText!)}"))
            .Order()
            .ToList();

        var documented = Operations(await GetDocumentAsync()).Select(o => o.Key).Order().ToList();

        Assert.Equal(running, documented);
        Assert.True(running.Count >= 28, $"Only {running.Count} endpoints found: is the scan still working?");
    }

    [Fact]
    public async Task EveryPathVariable_IsDeclaredAsARequiredParameter()
    {
        var problems = new List<string>();
        foreach (var (key, operation) in Operations(await GetDocumentAsync()))
        {
            var declared = Parameters(operation).Where(p => p.GetProperty("in").GetString() == "path")
                .Where(p => p.GetProperty("required").GetBoolean())
                .Select(p => p.GetProperty("name").GetString()).ToHashSet();
            problems.AddRange(PathVariable().Matches(key).Select(m => m.Groups[1].Value)
                .Where(name => !declared.Contains(name))
                .Select(name => $"{key}: {{{name}}} is not declared"));
        }

        Assert.Empty(problems);
    }

    [Fact]
    public async Task OnlyRegisterLoginAndRefresh_AreDocumentedWithoutAToken()
    {
        var operations = Operations(await GetDocumentAsync());

        var anonymous = operations.Where(o => !o.Value.TryGetProperty("security", out _)).Select(o => o.Key).Order();

        Assert.Equal(AnonymousOperations.Order(), anonymous);
        Assert.All(operations.Where(o => o.Value.TryGetProperty("security", out _)), o =>
        {
            Assert.Equal("Bearer", o.Value.GetProperty("security")[0].EnumerateObject().Single().Name);
            Assert.True(o.Value.GetProperty("responses").TryGetProperty("401", out _), $"{o.Key} does not document 401");
        });
    }

    [Theory]
    [InlineData("GET /api/v1/organizations/{orgId}/tasks", false)] // Viewer: every member may call it
    [InlineData("PATCH /api/v1/organizations/{orgId}/tasks/{taskId}", true)] // Member
    [InlineData("DELETE /api/v1/organizations/{orgId}/tasks/{taskId}", true)] // Admin
    [InlineData("DELETE /api/v1/organizations/{orgId}", true)] // Owner
    public async Task OrganizationRoutes_Document404_And403OnlyAboveViewer(string key, bool forbiddenPossible)
    {
        var responses = Operations(await GetDocumentAsync())[key].GetProperty("responses");

        Assert.True(responses.TryGetProperty("404", out var notFound));
        Assert.Equal(forbiddenPossible, responses.TryGetProperty("403", out _));
        Assert.Equal(
            "#/components/schemas/ProblemDetails",
            notFound.GetProperty("content").GetProperty("application/problem+json").GetProperty("schema").GetProperty("$ref").GetString());
    }

    [Fact]
    public async Task ErrorResponses_FollowFromWhatTheEndpointDoes()
    {
        var operations = Operations(await GetDocumentAsync());

        static string[] Codes(JsonElement operation) =>
            [.. operation.GetProperty("responses").EnumerateObject().Select(r => r.Name).Order()];

        Assert.Equal(["200", "400", "429"], Codes(operations["POST /api/v1/auth/login"]));
        Assert.Equal(["201", "400", "409", "429"], Codes(operations["POST /api/v1/auth/register"]));
        Assert.Equal(["200", "401"], Codes(operations["GET /api/v1/users/me"]));
        Assert.Equal(["200", "400", "401", "403", "404", "409", "428"], Codes(operations["PATCH /api/v1/organizations/{orgId}/tasks/{taskId}"]));
    }

    [Fact]
    public async Task PartialUpdateFields_AreOptionalValues_NullableOnlyWhereNullClearsThem()
    {
        var schemas = (await GetDocumentAsync()).GetProperty("components").GetProperty("schemas");
        var update = schemas.GetProperty("UpdateTaskRequest");
        var properties = update.GetProperty("properties");

        Assert.False(update.TryGetProperty("required", out _));
        Assert.Equal(["description", "dueDate", "priority", "status", "title"], properties.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("string", properties.GetProperty("title").GetProperty("type").GetString());
        Assert.Equal(["null", "string"], properties.GetProperty("description").GetProperty("type").EnumerateArray().Select(t => t.GetString()).Order());
        Assert.Equal("date", properties.GetProperty("dueDate").GetProperty("format").GetString());
        Assert.Equal("#/components/schemas/TaskItemStatus", properties.GetProperty("status").GetProperty("$ref").GetString());
        Assert.DoesNotContain(schemas.EnumerateObject(), s => s.Name.StartsWith("PatchField", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QueryParameters_UseTheCamelCaseNamesFromApiMd()
    {
        var list = Operations(await GetDocumentAsync())["GET /api/v1/organizations/{orgId}/tasks"];

        var query = Parameters(list).Where(p => p.GetProperty("in").GetString() == "query").Select(p => p.GetProperty("name").GetString()).Order();

        Assert.Equal(["assigneeId", "dueFrom", "dueTo", "page", "pageSize", "priority", "projectId", "search", "sort", "status"], query);
    }

    [Fact]
    public async Task ReferencePage_RunsOnlyItsOwnScripts_FromThisServer()
    {
        using var client = factory.CreateClient();

        using var page = await client.GetAsync(new Uri("/docs/", UriKind.Relative), Ct);
        var html = await page.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var policy = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        var nonce = Assert.Single(NonceInPolicy().Matches(policy)).Groups[1].Value;
        Assert.Contains("connect-src 'self';", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("'unsafe-inline'", ScriptSources(policy), StringComparison.Ordinal);

        var scripts = ScriptTag().Matches(html).Select(m => m.Value).ToList();
        Assert.NotEmpty(scripts);
        Assert.All(scripts, tag => Assert.Contains($"nonce=\"{nonce}\"", tag, StringComparison.Ordinal));
        Assert.DoesNotMatch(ExternalSource(), html);

        // A fresh nonce per response: a nonce an attacker saw once is useless afterwards.
        using var again = await client.GetAsync(new Uri("/docs/", UriKind.Relative), Ct);
        Assert.NotEqual(policy, Assert.Single(again.Headers.GetValues("Content-Security-Policy")));

        using var bundle = await client.GetAsync(new Uri("/docs/scalar.js", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, bundle.StatusCode);
    }

    [Fact]
    public async Task TheApiItself_KeepsTheStrictPolicy()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct);

        Assert.Equal("default-src 'none'; frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/docs/")]
    public async Task CanBeTurnedOff(string path)
    {
        using var disabled = factory.WithWebHostBuilder(b => b.UseSetting("ApiDocumentation:Enabled", "false"));
        using var client = disabled.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);

        // Unknown routes need a token (fallback policy), so an anonymous caller gets 401.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<JsonElement> GetDocumentAsync()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    private static Dictionary<string, JsonElement> Operations(JsonElement document) =>
        document.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Where(op => op.Name != "parameters")
                .Select(op => KeyValuePair.Create($"{op.Name.ToUpperInvariant()} {path.Name}", op.Value)))
            .ToDictionary();

    private static JsonElement[] Parameters(JsonElement operation) =>
        operation.TryGetProperty("parameters", out var parameters) ? [.. parameters.EnumerateArray()] : [];

    /// <summary>Route template as OpenAPI writes it: no constraints, no trailing slash.</summary>
    private static string Normalize(string route) => RouteConstraint().Replace(route, "}").TrimEnd('/');

    private static string ScriptSources(string policy) =>
        policy.Split(';').Single(d => d.Trim().StartsWith("script-src", StringComparison.Ordinal));

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex PathVariable();

    [GeneratedRegex(@":[^}]*\}")]
    private static partial Regex RouteConstraint();

    [GeneratedRegex(@"script-src 'self' 'nonce-([A-Za-z0-9+/=_-]+)'")]
    private static partial Regex NonceInPolicy();

    [GeneratedRegex(@"<script[^>]*>")]
    private static partial Regex ScriptTag();

    [GeneratedRegex(@"(src|href)=""https?://")]
    private static partial Regex ExternalSource();
}