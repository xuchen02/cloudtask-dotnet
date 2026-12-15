using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CloudTask.IntegrationTests.Security;

/// <summary>
/// #23 / NFR-1. No database needed: the limiter counts requests whatever their outcome, so an
/// empty login (400 from validation) is enough to spend the allowance.
/// </summary>
public sealed class RateLimitingTests
{
    private const string Login = "/api/v1/auth/login";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OverTheLimit_AuthRequestsGet429ProblemDetails_WithRetryAfter()
    {
        await using var factory = new LimitedApiFactory(permitLimit: 3, windowSeconds: 60);
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync(client, "203.0.113.1"));
        }

        using var response = await SendLoginAsync(client, "203.0.113.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var retryAfter = int.Parse(Assert.Single(response.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(retryAfter, 1, 60);

        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(429, problem.GetProperty("status").GetInt32());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task TheLimitIsPerClientIp()
    {
        await using var factory = new LimitedApiFactory(permitLimit: 2, windowSeconds: 60);
        using var client = factory.CreateClient();

        await LoginStatusAsync(client, "203.0.113.1");
        await LoginStatusAsync(client, "203.0.113.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginStatusAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync(client, "198.51.100.7"));
    }

    [Fact]
    public async Task EveryAuthEndpoint_SharesTheLimit_ButOtherEndpointsAreNotLimited()
    {
        await using var factory = new LimitedApiFactory(permitLimit: 1, windowSeconds: 60);
        using var client = factory.CreateClient();
        const string ip = "203.0.113.1";

        Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync(client, ip));
        foreach (var path in new[] { "/api/v1/auth/register", "/api/v1/auth/refresh", "/api/v1/auth/logout", Login })
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(client, HttpMethod.Post, path, ip, new { }));
        }

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, HttpMethod.Get, "/health/live", ip));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client, HttpMethod.Get, "/api/v1/users/me", ip));
    }

    [Fact]
    public async Task TheAllowanceComesBack_AfterTheWindow()
    {
        await using var factory = new LimitedApiFactory(permitLimit: 1, windowSeconds: 1);
        using var client = factory.CreateClient();

        await LoginStatusAsync(client, "203.0.113.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginStatusAsync(client, "203.0.113.1"));

        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync(client, "203.0.113.1"));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(10, 0)]
    public async Task InvalidLimits_StopTheApiAtStartup(int permitLimit, int windowSeconds)
    {
        await using var factory = new LimitedApiFactory(permitLimit, windowSeconds);

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("RateLimiting:Auth", error.Message, StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    private static async Task<HttpStatusCode> LoginStatusAsync(HttpClient client, string ip) =>
        await StatusAsync(client, HttpMethod.Post, Login, ip, new { });

    private static async Task<HttpResponseMessage> SendLoginAsync(HttpClient client, string ip)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Login) { Content = JsonContent.Create(new { }) };
        request.Headers.Add(LimitedApiFactory.ClientIpHeader, ip);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, HttpMethod method, string path, string ip, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(LimitedApiFactory.ClientIpHeader, ip);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    /// <summary>
    /// Small limits, and a test-only middleware that sets the connection IP from a header: the
    /// in-memory server has no network connection, so every request would otherwise share one IP.
    /// </summary>
    private sealed class LimitedApiFactory(int permitLimit, int windowSeconds) : CloudTaskApiFactory(NoDatabaseApiFactory.UnreachableDatabase)
    {
        public const string ClientIpHeader = "X-Test-Client-Ip";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("RateLimiting:Auth:PermitLimit", permitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("RateLimiting:Auth:WindowSeconds", windowSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, ClientIpFromHeader>());
        }
    }

    private sealed class ClientIpFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[LimitedApiFactory.ClientIpHeader], out var ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}