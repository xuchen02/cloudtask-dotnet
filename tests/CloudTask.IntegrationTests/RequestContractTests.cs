using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using CloudTask.IntegrationTests.Infrastructure;

namespace CloudTask.IntegrationTests;

/// <summary>
/// What clients get back when a request cannot be used as sent (#18): always 400 (or 415) as
/// Problem Details with a <c>traceId</c> to quote in a bug report, and never parser internals.
/// These requests fail before any database access.
/// </summary>
public sealed class RequestContractTests(NoDatabaseApiFactory factory) : IClassFixture<NoDatabaseApiFactory>
{
    private const string Register = "/api/v1/auth/register";

    [Theory]
    [InlineData("""{ "email": "ana@example.com", "password": """)] // truncated JSON
    [InlineData("""{ "email": 5, "password": "correct horse battery", "displayName": "Ana" }""")] // wrong type
    [InlineData("""[ "not", "an", "object" ]""")]
    [InlineData("")]
    public async Task UnreadableBodies_Are400ProblemDetails_WithoutInternals(string body)
    {
        var (status, problem, raw) = await PostAsync(Register, body);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        AssertTraceId(problem);
        Assert.DoesNotContain("System.", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownProperties_AreRejected_SoTyposAndExtraFieldsCannotPassSilently()
    {
        // "isAdmin" is the classic mass-assignment attempt; a typo such as "pasword" is the classic mistake.
        var (status, problem, _) = await PostAsync(Register,
            """{ "email": "ana@example.com", "password": "correct horse battery", "displayName": "Ana", "isAdmin": true }""");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        AssertTraceId(problem);
    }

    [Fact]
    public async Task ValidationErrors_ListEachField_WithATraceId()
    {
        var (status, problem, _) = await PostAsync(Register, """{ "email": "not-an-email", "password": "short", "displayName": "" }""");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        var errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("email", out _));
        Assert.True(errors.TryGetProperty("password", out _));
        Assert.True(errors.TryGetProperty("displayName", out _));
        AssertTraceId(problem);
    }

    [Fact]
    public async Task NonJsonContent_Is415ProblemDetails_ForAuthenticatedCallers()
    {
        // Anonymous callers get 401 instead: ASP.NET answers a content-type mismatch through an
        // internal endpoint, which the fail-closed authorization fallback also protects (docs/API.md).
        var (status, problem, _) = await PostAsync("/api/v1/organizations", "name=Acme", "text/plain", factory.CreateAuthenticatedClient());

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
        AssertTraceId(problem);
    }

    [Fact]
    public async Task Unauthenticated_Is401ProblemDetails_WithATraceId()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/v1/users/me", UriKind.Relative), TestContext.Current.CancellationToken);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        AssertTraceId(problem);
    }

    private static void AssertTraceId(JsonElement problem) =>
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));

    private async Task<(HttpStatusCode Status, JsonElement Problem, string Raw)> PostAsync(
        string path, string body, string mediaType = "application/json", HttpClient? authenticated = null)
    {
        using var client = authenticated ?? factory.CreateClient();
        using var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);

        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), content, TestContext.Current.CancellationToken);
        var raw = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return (response.StatusCode, JsonDocument.Parse(raw).RootElement.Clone(), raw);
    }
}