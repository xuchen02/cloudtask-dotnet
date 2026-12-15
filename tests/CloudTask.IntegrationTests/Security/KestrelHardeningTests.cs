using System.Net;
using System.Text;

using CloudTask.Api.Security;
using CloudTask.IntegrationTests.Infrastructure;

namespace CloudTask.IntegrationTests.Security;

/// <summary>
/// #23: the body size limit and the Server header are Kestrel behavior, which the in-memory test
/// server does not have, so these tests start the API on a real Kestrel listener (loopback, random port).
/// </summary>
public sealed class KestrelHardeningTests : IAsyncLifetime
{
    private readonly CloudTaskApiFactory _factory = new(NoDatabaseApiFactory.UnreachableDatabase);
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _factory.UseKestrel(0);
        _factory.StartServer();
        _client = _factory.CreateClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ABodyOverTheLimit_Is413ProblemDetails()
    {
        using var response = await PostLoginAsync(passwordLength: (int)RequestLimits.MaxBodyBytes);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ABodyJustUnderTheLimit_ReachesValidation()
    {
        // Still far too long for a password (128): proves the body was read and validated.
        using var response = await PostLoginAsync(passwordLength: (int)RequestLimits.MaxBodyBytes - 100);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Responses_DoNotAdvertiseTheServerSoftware()
    {
        using var response = await _client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Server"));
    }

    private async Task<HttpResponseMessage> PostLoginAsync(int passwordLength)
    {
        var json = $$"""{"email":"ana@example.com","password":"{{new string('x', passwordLength)}}"}""";
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _client.PostAsync(new Uri("/api/v1/auth/login", UriKind.Relative), content, Ct);
    }
}