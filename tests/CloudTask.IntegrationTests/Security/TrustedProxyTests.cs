using System.Globalization;
using System.Net;
using System.Net.Http.Json;

using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Security;

/// <summary>
/// #29: behind the Azure ingress, X-Forwarded-For carries the real client IP, but only a trusted
/// proxy may set it. The rate limit is the observable effect: requests share a bucket exactly
/// when the API believes they come from the same client. No database needed.
/// </summary>
public sealed class TrustedProxyTests
{
    private const string Login = "/api/v1/auth/login";
    private const string TrustedNetwork = "10.0.0.0/8";
    private const string Proxy = "10.1.2.3";
    private const int Limit = 2;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThroughATrustedProxy_EachForwardedClient_GetsItsOwnLimit()
    {
        await using var factory = new ProxyApiFactory(TrustedNetwork);
        using var client = factory.CreateClient();

        await SpendLimitAsync(client, Proxy, forwardedFor: "203.0.113.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(client, Proxy, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.BadRequest, await LoginAsync(client, Proxy, "203.0.113.2"));
    }

    [Fact]
    public async Task FromAnUntrustedAddress_ASpoofedForwardedFor_IsIgnored()
    {
        await using var factory = new ProxyApiFactory(TrustedNetwork);
        using var client = factory.CreateClient();
        const string attacker = "198.51.100.7";

        // A new fake client IP on every request would escape the limit if the header were believed.
        for (var i = 0; i < Limit; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await LoginAsync(client, attacker, $"192.0.2.{i}"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(client, attacker, "192.0.2.99"));
    }

    [Fact]
    public async Task ThroughATrustedProxy_EntriesWrittenByTheClient_AreIgnored()
    {
        await using var factory = new ProxyApiFactory(TrustedNetwork);
        using var client = factory.CreateClient();

        // The client sends its own X-Forwarded-For; the proxy appends the real address at the end.
        for (var i = 0; i < Limit; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await LoginAsync(client, Proxy, $"192.0.2.{i}, 203.0.113.1"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(client, Proxy, "192.0.2.99, 203.0.113.1"));
    }

    [Fact]
    public async Task OnlyTheHopAddedByTheProxy_IsBelieved_EvenWhenItIsInATrustedNetwork()
    {
        await using var factory = new ProxyApiFactory(TrustedNetwork);
        using var client = factory.CreateClient();

        // A caller inside the trusted network (say, another service in the same environment) must
        // not be able to pass on an address it chose: only one hop is unwrapped, never two.
        for (var i = 0; i < Limit; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await LoginAsync(client, Proxy, $"192.0.2.{i}, 10.5.5.5"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(client, Proxy, "192.0.2.99, 10.5.5.5"));
    }

    [Fact]
    public async Task WithNoTrustedNetworks_EvenAPrivateAddress_IsNotTrusted()
    {
        await using var factory = new ProxyApiFactory(knownNetwork: null);
        using var client = factory.CreateClient();

        for (var i = 0; i < Limit; i++)
        {
            await LoginAsync(client, Proxy, $"203.0.113.{i}");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(client, Proxy, "203.0.113.99"));
    }

    [Fact]
    public async Task HttpsSeenByATrustedProxy_TurnsOnHsts_ButAClaimFromElsewhereDoesNot()
    {
        await using var factory = new ProxyApiFactory(TrustedNetwork);
        using var client = factory.CreateClient();

        using var viaProxy = await HealthAsync(client, Proxy, forwardedProto: "https");
        using var direct = await HealthAsync(client, "198.51.100.7", forwardedProto: "https");

        Assert.True(viaProxy.Headers.Contains("Strict-Transport-Security"));
        Assert.False(direct.Headers.Contains("Strict-Transport-Security"));
    }

    [Theory]
    [InlineData("10.0.0.0/33")]
    [InlineData("not-a-network")]
    [InlineData("10.0.0.1")]
    public async Task AnInvalidNetwork_StopsTheApiAtStartup(string network)
    {
        await using var factory = new ProxyApiFactory(network);

        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("ForwardedHeaders:KnownNetworks", error.Message, StringComparison.Ordinal);
        Assert.Contains(network, error.Message, StringComparison.Ordinal);
    }

    private static async Task SpendLimitAsync(HttpClient client, string connectionIp, string forwardedFor)
    {
        for (var i = 0; i < Limit; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await LoginAsync(client, connectionIp, forwardedFor));
        }
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient client, string connectionIp, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Login) { Content = JsonContent.Create(new { }) };
        request.Headers.Add(ClientIpFromHeader.Header, connectionIp);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> HealthAsync(HttpClient client, string connectionIp, string forwardedProto)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add(ClientIpFromHeader.Header, connectionIp);
        request.Headers.Add("X-Forwarded-Proto", forwardedProto);

        // HSTS is never sent to localhost, which is the in-memory server's default host.
        request.Headers.Host = "api.example.com";
        return await client.SendAsync(request, Ct);
    }

    private sealed class ProxyApiFactory(string? knownNetwork) : CloudTaskApiFactory(NoDatabaseApiFactory.UnreachableDatabase)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("RateLimiting:Auth:PermitLimit", Limit.ToString(CultureInfo.InvariantCulture));
            if (knownNetwork is not null)
            {
                builder.UseSetting("ForwardedHeaders:KnownNetworks:0", knownNetwork);
            }

            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, ClientIpFromHeader>());
        }
    }
}