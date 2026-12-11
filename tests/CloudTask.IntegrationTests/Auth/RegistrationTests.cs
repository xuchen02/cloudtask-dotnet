using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using CloudTask.Application.Abstractions;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Auth;

[Collection(DatabaseTestGroup.Name)]
public sealed class RegistrationTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private const string Password = "correct horse battery";

    private CloudTaskApiFactory _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _client = _factory.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Register_WithValidData_Returns201AndStoresOnlyAHash()
    {
        using var response = await RegisterAsync("  Ana@Example.COM ", Password, "Ana");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/v1/users/me", response.Headers.Location?.OriginalString);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("ana@example.com", body.GetProperty("email").GetString());
        Assert.Equal("Ana", body.GetProperty("displayName").GetString());
        Assert.True(body.TryGetProperty("id", out _));
        Assert.False(body.TryGetProperty("passwordHash", out _));

        await using var db = database.CreateDbContext();
        var user = await db.Users.SingleAsync(Ct);
        Assert.NotEqual(Password, user.PasswordHash);
        var hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        Assert.Equal(PasswordCheck.Success, hasher.Verify(user.PasswordHash, Password));
    }

    [Fact]
    public async Task Register_EmailAlreadyUsedInAnyCase_Returns409ProblemDetails()
    {
        using var first = await RegisterAsync("ana@example.com", Password, "Ana");
        using var second = await RegisterAsync("ANA@example.com", Password, "Other Ana");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("application/problem+json", second.Content.Headers.ContentType?.MediaType);

        await using var db = database.CreateDbContext();
        Assert.Equal(1, await db.Users.CountAsync(Ct));
    }

    [Fact]
    public async Task Register_InvalidInput_Returns400WithErrorsPerField()
    {
        using var response = await RegisterAsync("not-an-email", "short", "");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("email", out _));
        Assert.True(errors.TryGetProperty("password", out _));
        Assert.True(errors.TryGetProperty("displayName", out _));

        await using var db = database.CreateDbContext();
        Assert.Equal(0, await db.Users.CountAsync(Ct));
    }

    [Fact]
    public async Task Register_PasswordIsNeverEchoed()
    {
        using var response = await RegisterAsync("ana@example.com", Password, "Ana");
        var raw = await response.Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain(Password, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("AQAAAA", raw, StringComparison.Ordinal); // prefix of every Identity v3 hash
    }

    private Task<HttpResponseMessage> RegisterAsync(string email, string password, string displayName) =>
        _client.PostAsJsonAsync(
            new Uri("/api/v1/auth/register", UriKind.Relative),
            new { email, password, displayName },
            Ct);
}