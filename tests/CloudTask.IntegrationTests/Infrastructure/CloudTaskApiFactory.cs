using System.Security.Cryptography;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CloudTask.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the API in memory for tests against the given database. Uses a non-Development
/// environment so tests see exactly what production clients see (no developer exception page).
/// </summary>
public class CloudTaskApiFactory(string connectionString) : WebApplicationFactory<Program>
{
    /// <summary>Fresh random signing key per factory: no secret is ever committed, not even for tests.</summary>
    public string JwtSigningKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:CloudTask", connectionString);
        builder.UseSetting("Jwt:SigningKey", JwtSigningKey);
    }
}

/// <summary>
/// API whose database address has nothing listening: for tests that must not need a database,
/// or that simulate losing it. Fast and deterministic, no Docker required.
/// </summary>
public sealed class NoDatabaseApiFactory() : CloudTaskApiFactory(UnreachableDatabase)
{
    public const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=cloudtask;Username=test;Password=test;Timeout=2";
}