using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace CloudTask.Api.Health;

/// <summary>
/// Liveness and readiness endpoints, used by Docker and Azure Container Apps probes.
/// </summary>
public static class HealthCheckEndpoints
{
    /// <summary>Tag for checks that must pass before the API receives traffic (e.g. PostgreSQL).</summary>
    public const string ReadyTag = "ready";

    public static IEndpointRouteBuilder MapCloudTaskHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        // Liveness: the process is running and can serve HTTP. Runs no dependency checks,
        // so a database outage does not make the orchestrator restart healthy containers.
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
        })
        .AllowAnonymous(); // probes from the orchestrator carry no token

        // Readiness: every dependency tagged "ready" is reachable.
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag),
        })
        .AllowAnonymous(); // probes from the orchestrator carry no token

        return endpoints;
    }
}