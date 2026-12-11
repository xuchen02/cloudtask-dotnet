using System.Net;
using System.Text.Json;

using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests;

public sealed class ErrorHandlingTests(NoDatabaseApiFactory factory) : IClassFixture<NoDatabaseApiFactory>
{
    private const string ProblemJson = "application/problem+json";
    private const string ThrowingPath = "/__test/throw";
    private const string SecretExceptionMessage = "Sensitive internal detail that must not leak";

    [Fact]
    public async Task UnknownRoute_Authenticated_ReturnsNotFoundProblemDetails()
    {
        using var client = factory.CreateAuthenticatedClient();

        using var response = await client.GetAsync(new Uri("/does-not-exist", UriKind.Relative), TestContext.Current.CancellationToken);
        using var problem = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(404, problem.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task UnknownRoute_Anonymous_ReturnsUnauthorizedProblemDetails()
    {
        // Secure by default: without a token every route answers 401, so anonymous callers cannot map the API.
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/does-not-exist", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task UnhandledException_ReturnsGenericProblemDetailsWithoutInternalDetails()
    {
        using var client = CreateClientWithThrowingEndpoint();

        using var response = await client.GetAsync(new Uri(ThrowingPath, UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var problem = JsonDocument.Parse(body);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(ProblemJson, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(500, problem.RootElement.GetProperty("status").GetInt32());
        Assert.True(problem.RootElement.TryGetProperty("traceId", out _), "traceId lets support correlate the error with logs.");
        Assert.DoesNotContain(SecretExceptionMessage, body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// Adds, for this test only, a middleware at the end of the pipeline that throws.
    /// It sits behind UseExceptionHandler, exactly like a failing endpoint would.
    /// </summary>
    private HttpClient CreateClientWithThrowingEndpoint() =>
        factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddTransient<IStartupFilter, ThrowingEndpointStartupFilter>()))
        .CreateAuthenticatedClient();

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

    private sealed class ThrowingEndpointStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Use((HttpContext context, RequestDelegate nextMiddleware) =>
                context.Request.Path == ThrowingPath
                    ? throw new InvalidOperationException(SecretExceptionMessage)
                    : nextMiddleware(context));
        };
    }
}