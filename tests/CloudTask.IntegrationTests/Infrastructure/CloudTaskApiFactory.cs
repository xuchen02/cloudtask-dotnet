using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CloudTask.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the API in memory for tests. Uses a non-Development environment so tests see
/// exactly what production clients see (no developer exception page).
/// </summary>
public sealed class CloudTaskApiFactory : WebApplicationFactory<Program>
{
    /// <summary>
    /// Points at a port where nothing listens, so tests that do not need a database stay fast
    /// and deterministic. A real PostgreSQL (Testcontainers) is introduced in #11.
    /// </summary>
    public const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=cloudtask;Username=test;Password=test;Timeout=2";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:CloudTask", UnreachableDatabase);
    }
}