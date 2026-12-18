using System.Text.Json.Serialization;

using CloudTask.Api.Auth;
using CloudTask.Api.Endpoints;
using CloudTask.Api.Errors;
using CloudTask.Api.Health;
using CloudTask.Api.OpenApi;
using CloudTask.Api.Security;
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

// Abuse limits (#23): per-IP rate limit on /auth, small request bodies, no Server header.
builder.Services.AddAuthRateLimiting(builder.Configuration);

// Client IP and scheme from X-Forwarded-* only when sent by a trusted proxy network (#29).
builder.Services.AddTrustedProxies(builder.Configuration);

// OpenAPI document and interactive reference page (see ApiDocumentation).
builder.Services.AddApiDocumentation();
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = RequestLimits.MaxBodyBytes;
});
builder.Services.AddHsts(hsts => hsts.MaxAge = TimeSpan.FromDays(365));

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

// Before anything that reads the client IP or the scheme (rate limiting, HSTS).
app.UseTrustedProxies();

// Early, so every response gets the headers, including errors written further down.
app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment())
{
    // Only sent over HTTPS. TLS ends at the ingress in Azure (M7), which also refuses plain HTTP.
    app.UseHsts();
}

// Unhandled exceptions: logged, then answered with Problem Details (no stack trace).
app.UseExceptionHandler();

// Empty error responses (404, 405...) also get a Problem Details body.
app.UseStatusCodePages();

// Before authentication: rejected /auth floods cost no token validation or database work.
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapCloudTaskHealthChecks();
app.MapApiDocumentation();
app.MapAuthEndpoints();
app.MapOrganizationEndpoints();

app.Run();