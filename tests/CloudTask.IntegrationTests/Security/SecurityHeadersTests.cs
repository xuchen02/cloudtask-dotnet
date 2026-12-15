using System.Net;
using System.Net.Http.Json;

using CloudTask.IntegrationTests.Infrastructure;

namespace CloudTask.IntegrationTests.Security;

/// <summary>#23: hardening headers on every response, errors included. No database needed.</summary>
public sealed class SecurityHeadersTests(NoDatabaseApiFactory factory) : IClassFixture<NoDatabaseApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, HttpStatusCode> Responses => new()
    {
        { "GET", "/health/live", HttpStatusCode.OK },
        { "GET", "/api/v1/users/me", HttpStatusCode.Unauthorized },
        { "POST", "/api/v1/auth/login", HttpStatusCode.BadRequest },

        // A valid login needs the (unreachable) database: the generic 500 must carry them too.
        { "LOGIN", "/api/v1/auth/login", HttpStatusCode.InternalServerError },
    };

    [Theory]
    [MemberData(nameof(Responses))]
    public async Task EveryResponse_CarriesTheHardeningHeaders(string method, string path, HttpStatusCode expected)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(method == "GET" ? HttpMethod.Get : HttpMethod.Post, path);
        if (method != "GET")
        {
            request.Content = method == "LOGIN"
                ? JsonContent.Create(new { email = "ana@example.com", password = "correct horse battery staple" })
                : JsonContent.Create(new { });
        }

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Header(response, "X-Frame-Options"));
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", Header(response, "Content-Security-Policy"));
        Assert.Equal("no-referrer", Header(response, "Referrer-Policy"));
        Assert.Equal("no-store", Header(response, "Cache-Control"));
    }

    [Fact]
    public async Task Hsts_IsSentOverHttps_ForAYear()
    {
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://api.cloudtask.test") });

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.Equal("max-age=31536000", Header(response, "Strict-Transport-Security"));
    }

    [Fact]
    public async Task Hsts_IsNotSentOverPlainHttp()
    {
        // Browsers ignore it there anyway (RFC 6797 §8.1); sending it would only mislead.
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("http://api.cloudtask.test") });

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : null;
}