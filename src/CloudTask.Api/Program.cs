using System.Text.Json.Serialization;

using CloudTask.Api.Auth;
using CloudTask.Api.Endpoints;
using CloudTask.Api.Errors;
using CloudTask.Api.Health;
using CloudTask.Application;
using CloudTask.Infrastructure;
using CloudTask.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Fail fast with a clear message instead of failing on the first database call.
// Locally: `dotnet user-secrets set "ConnectionStrings:CloudTask" "..."`; in containers/Azure:
// the ConnectionStrings__CloudTask environment variable (from Key Vault in production).
var connectionString = builder.Configuration.GetConnectionString("CloudTask")
    ?? throw new InvalidOperationException(
        "Connection string 'CloudTask' is not configured. See README > Local database.");

builder.Services.AddApplication();
builder.Services.AddInfrastructure(connectionString);
builder.Services.AddCloudTaskAuthentication(builder.Configuration);

// JSON contract: camelCase (default) and enums as strings (docs/API.md). Unknown properties are
// rejected (400): a typo such as "titel" in a PATCH would otherwise change nothing and still
// return 200, and extra fields such as "isAdmin" are refused instead of silently dropped.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
});

// Errors are returned as RFC 9457 Problem Details (application/problem+json).
// Business errors map to 400/409; everything else becomes a generic 500.
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApplicationExceptionHandler>();

// Readiness depends on PostgreSQL being reachable; liveness does not (see HealthCheckEndpoints).
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("postgresql", tags: [HealthCheckEndpoints.ReadyTag]);

var app = builder.Build();

// Unhandled exceptions: logged, then answered with Problem Details (no stack trace).
app.UseExceptionHandler();

// Empty error responses (404, 405...) also get a Problem Details body.
app.UseStatusCodePages();

app.UseAuthentication();
app.UseAuthorization();

app.MapCloudTaskHealthChecks();
app.MapAuthEndpoints();
app.MapOrganizationEndpoints();

app.Run();