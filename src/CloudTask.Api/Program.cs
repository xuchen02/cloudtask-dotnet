using CloudTask.Api.Health;

var builder = WebApplication.CreateBuilder(args);

// Errors are returned as RFC 9457 Problem Details (application/problem+json).
builder.Services.AddProblemDetails();

// Dependency checks are added with the "ready" tag as dependencies appear (PostgreSQL in M2).
builder.Services.AddHealthChecks();

var app = builder.Build();

// Unhandled exceptions: logged, then answered with a generic 500 Problem Details (no stack trace).
app.UseExceptionHandler();

// Empty error responses (404, 405...) also get a Problem Details body.
app.UseStatusCodePages();

app.MapCloudTaskHealthChecks();

app.Run();