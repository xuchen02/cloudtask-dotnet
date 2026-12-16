using Microsoft.AspNetCore.HttpOverrides;

using IPNetwork = System.Net.IPNetwork;

namespace CloudTask.Api.Security;

/// <summary>
/// Behind a reverse proxy (the Azure Container Apps ingress) the connection comes from the proxy,
/// so the real client IP and scheme are in <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c>.
/// Those headers are only believed when the connection itself comes from a network listed in
/// <c>ForwardedHeaders:KnownNetworks</c>. Anyone else's headers are ignored. With nothing
/// configured (local runs, tests) the middleware is not added at all, so no header is believed
/// (#29, ADR-016). Note that the middleware with EMPTY trusted lists would trust every source.
/// </summary>
internal static class TrustedProxies
{
    public const string KnownNetworksKey = "ForwardedHeaders:KnownNetworks";

    public static IServiceCollection AddTrustedProxies(this IServiceCollection services, IConfiguration configuration)
    {
        // Parsed now, so a typo stops the API at startup instead of silently trusting nobody.
        var networks = ConfiguredNetworks(configuration);

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            // Only the last entry, the one the trusted proxy appended itself. Earlier entries were
            // written by the client and could be anything.
            options.ForwardLimit = 1;

            // The defaults trust loopback; here only the configured networks count.
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var network in networks)
            {
                options.KnownIPNetworks.Add(network);
            }
        });

        return services;
    }

    /// <summary>
    /// Adds the forwarded headers middleware only when trusted networks are configured. With
    /// empty KnownProxies and KnownIPNetworks the middleware would accept the headers from anyone.
    /// </summary>
    public static WebApplication UseTrustedProxies(this WebApplication app)
    {
        if (ConfiguredNetworks(app.Configuration).Count > 0)
        {
            app.UseForwardedHeaders();
        }

        return app;
    }

    private static IReadOnlyList<IPNetwork> ConfiguredNetworks(IConfiguration configuration) =>
        ParseNetworks(configuration.GetSection(KnownNetworksKey).Get<string[]>() ?? []);

    /// <summary>Turns CIDR strings such as <c>10.0.0.0/8</c> into networks, or explains which one is wrong.</summary>
    internal static IReadOnlyList<IPNetwork> ParseNetworks(IEnumerable<string> values) =>
        [.. values.Select(value => IPNetwork.TryParse(value?.Trim(), out var network)
            ? network
            : throw new InvalidOperationException(
                $"{KnownNetworksKey} contains '{value}', which is not a network in CIDR notation (for example 10.0.0.0/8)."))];
}