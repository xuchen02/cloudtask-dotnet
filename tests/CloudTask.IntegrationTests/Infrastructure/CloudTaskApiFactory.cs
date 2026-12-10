using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CloudTask.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the API in memory for tests. Uses a non-Development environment so tests see
/// exactly what production clients see (no developer exception page).
/// </summary>
public sealed class CloudTaskApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
    }
}