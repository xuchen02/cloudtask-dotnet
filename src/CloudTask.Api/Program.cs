using CloudTask.Api.Health;
using CloudTask.Infrastructure;
using CloudTask.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Fail fast with a clear message instead of failing on the first database call.
// Locally: `dotnet user-secrets set "ConnectionStrings:CloudTask" "..."`; in containers/Azure:
// the ConnectionStrings__CloudTask environment variable (from Key Vault in production).
var connectionString = builder.Configuration.GetConnectionString("CloudTask")
    ?? throw new InvalidOperationException(
        "Connection string 'CloudTask' is not configured. See README > Local database.");

builder.Services.AddInfrastructure(connectionString);

// Errors are returned as RFC 9457 Problem Details (application/problem+json).
builder.Services.AddProblemDetails();

// Readiness depends on PostgreSQL being reachable; liveness does not (see HealthCheckEndpoints).
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("postgresql", tags: [HealthCheckEndpoints.ReadyTag]);

var app = builder.Build();

// Unhandled exceptions: logged, then answered with a generic 500 Problem Details (no stack trace).
app.UseExceptionHandler();

// Empty error responses (404, 405...) also get a Problem Details body.
app.UseStatusCodePages();

app.MapCloudTaskHealthChecks();

app.Run();