using System.Net;

using Microsoft.AspNetCore.Mvc.Testing;

namespace CloudTask.IntegrationTests;

/// <summary>
/// Boots the real ASP.NET Core pipeline in memory (no network, no Docker) and calls it over HTTP.
/// </summary>
public sealed class ApiStartupTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Api_StartsAndServesRootEndpoint()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            new Uri("/", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task UnknownRoute_ReturnsNotFound()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            new Uri("/this-route-does-not-exist", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}