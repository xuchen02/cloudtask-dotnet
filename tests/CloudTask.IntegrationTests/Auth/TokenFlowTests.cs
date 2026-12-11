using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using CloudTask.Application.Abstractions;
using CloudTask.Application.Auth;
using CloudTask.Application.Common;
using CloudTask.Domain.Users;
using CloudTask.Infrastructure.Persistence;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CloudTask.IntegrationTests.Auth;

/// <summary>Login, access tokens, refresh rotation with reuse detection, and logout, over HTTP against PostgreSQL.</summary>
[Collection(DatabaseTestGroup.Name)]
public sealed class TokenFlowTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private const string Email = "ana@example.com";
    private const string Password = "correct horse battery";

    private CloudTaskApiFactory _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _client = _factory.CreateClient();

        using var registered = await PostAsync("register", new { email = Email, password = Password, displayName = "Ana" });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Login_ReturnsTokens_AndTheAccessTokenAuthenticatesTheUser()
    {
        var tokens = await LoginAsync();

        Assert.Equal("Bearer", tokens.TokenType);
        Assert.InRange(tokens.AccessTokenExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
        Assert.InRange(tokens.RefreshTokenExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromDays(6.99), TimeSpan.FromDays(7));

        using var me = await GetMeAsync(tokens.AccessToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(Email, (await me.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("email").GetString());
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownEmail_GetTheSame401()
    {
        using var wrongPassword = await PostAsync("login", new { email = Email, password = "wrong password!" });
        using var unknownEmail = await PostAsync("login", new { email = "nobody@example.com", password = Password });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        Assert.Equal("application/problem+json", wrongPassword.Content.Headers.ContentType?.MediaType);

        // Same title and detail: the response cannot be used to discover which emails have accounts.
        var a = await wrongPassword.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var b = await unknownEmail.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(a.GetProperty("title").GetString(), b.GetProperty("title").GetString());
        Assert.Equal(a.GetProperty("detail").GetString(), b.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Login_UpgradesAPasswordHashCreatedWithWeakerSettings()
    {
        var weakHasher = new PasswordHasher<User>(Options.Create(new PasswordHasherOptions { IterationCount = 100_000 }));
        await using (var db = database.CreateDbContext())
        {
            var user = await db.Users.SingleAsync(Ct);
            user.ChangePasswordHash(weakHasher.HashPassword(user, Password));
            await db.SaveChangesAsync(Ct);
        }

        await LoginAsync();

        await using var check = database.CreateDbContext();
        var hash = Convert.FromBase64String((await check.Users.SingleAsync(Ct)).PasswordHash);
        Assert.Equal(210_000u, BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(5)));
    }

    [Fact]
    public async Task ProtectedEndpoint_RejectsMissingForgedAndUnsignedTokens()
    {
        using var noToken = await GetMeAsync(accessToken: null);
        using var forged = await GetMeAsync(CreateTokenSignedWith(RandomNumberGenerator.GetBytes(32)));
        using var unsigned = await GetMeAsync(CreateUnsignedToken());

        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
    }

    [Fact]
    public async Task RefreshTokens_AreStoredOnlyAsHashes()
    {
        var tokens = await LoginAsync();

        await using var db = database.CreateDbContext();
        var stored = await db.RefreshTokens.SingleAsync(Ct);
        Assert.NotEqual(tokens.RefreshToken, stored.TokenHash);
        Assert.Equal(_factory.Services.GetRequiredService<ITokenService>().HashRefreshToken(tokens.RefreshToken), stored.TokenHash);
    }

    [Fact]
    public async Task Refresh_RotatesTheToken_AndTheOldOneStopsWorking()
    {
        var first = await LoginAsync();

        var second = await RefreshAsync(first.RefreshToken);

        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        using var me = await GetMeAsync(second.AccessToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        await using var db = database.CreateDbContext();
        var family = await db.RefreshTokens.ToListAsync(Ct);
        Assert.Equal(2, family.Count);
        Assert.Single(family.Select(t => t.FamilyId).Distinct());
        Assert.Single(family, t => t.RevokedAt is null);
    }

    [Fact]
    public async Task Refresh_ReusingARotatedToken_RevokesTheWholeSession()
    {
        var stolen = await LoginAsync();
        var legitimate = await RefreshAsync(stolen.RefreshToken);

        // An attacker replays the old token: rejected, and the family is revoked...
        using var replay = await PostAsync("refresh", new { refreshToken = stolen.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        // ...so the newest token stops working too, and the real user must log in again.
        using var afterReuse = await PostAsync("refresh", new { refreshToken = legitimate.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, afterReuse.StatusCode);

        await using var db = database.CreateDbContext();
        Assert.All(await db.RefreshTokens.ToListAsync(Ct), t => Assert.NotNull(t.RevokedAt));
    }

    [Fact]
    public async Task Refresh_ConcurrentRequestsWithTheSameToken_OnlyOneSucceeds()
    {
        var tokens = await LoginAsync();

        // Whatever the interleaving (conflict on save, or reuse detection), exactly one request may win.
        var responses = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => PostAsync("refresh", new { refreshToken = tokens.RefreshToken })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Array.ForEach(responses, r => r.Dispose());
    }

    [Fact]
    public async Task Refresh_WhenAnotherRequestRotatesTheTokenBetweenReadAndSave_Returns401()
    {
        // The concurrent test above may not interleave in memory, so this one forces the race:
        // our request has already read the token when another request revokes it.
        var tokens = await LoginAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        var tokenService = scope.ServiceProvider.GetRequiredService<ITokenService>();
        var hash = tokenService.HashRefreshToken(tokens.RefreshToken);

        var ourContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await ourContext.RefreshTokens.SingleAsync(t => t.TokenHash == hash, Ct); // read (now tracked, still active)

        await using (var otherRequest = database.CreateDbContext())
        {
            (await otherRequest.RefreshTokens.SingleAsync(t => t.TokenHash == hash, Ct)).Revoke(DateTimeOffset.UtcNow);
            await otherRequest.SaveChangesAsync(Ct); // row version (xmin) changes
        }

        var handler = scope.ServiceProvider.GetRequiredService<RefreshHandler>();
        var exception = await Assert.ThrowsAsync<UnauthorizedException>(() =>
            handler.HandleAsync(new RefreshRequest(tokens.RefreshToken), Ct));

        Assert.IsType<DbUpdateConcurrencyException>(exception.InnerException);
    }

    [Fact]
    public async Task Refresh_UnknownOrExpiredToken_Returns401()
    {
        const string expiredValue = "an-expired-refresh-token-value";
        var hash = _factory.Services.GetRequiredService<ITokenService>().HashRefreshToken(expiredValue);
        await using (var db = database.CreateDbContext())
        {
            var user = await db.Users.SingleAsync(Ct);
            db.RefreshTokens.Add(RefreshToken.Issue(user.Id, hash, Guid.CreateVersion7(), DateTimeOffset.UtcNow.AddDays(-8), TimeSpan.FromDays(7)));
            await db.SaveChangesAsync(Ct);
        }

        using var expired = await PostAsync("refresh", new { refreshToken = expiredValue });
        using var unknown = await PostAsync("refresh", new { refreshToken = "never-issued" });

        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
    }

    [Fact]
    public async Task Logout_EndsTheSession()
    {
        var tokens = await LoginAsync();

        using var logout = await PostAsync("logout", new { refreshToken = tokens.RefreshToken }, tokens.AccessToken);
        using var refresh = await PostAsync("refresh", new { refreshToken = tokens.RefreshToken });

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Logout_RequiresAnAccessToken_AndCannotEndSomeoneElsesSession()
    {
        var ana = await LoginAsync();
        using var bobRegistered = await PostAsync("register", new { email = "bob@example.com", password = Password, displayName = "Bob" });
        var bob = await LoginAsync("bob@example.com");

        using var anonymous = await PostAsync("logout", new { refreshToken = ana.RefreshToken });
        using var asBob = await PostAsync("logout", new { refreshToken = ana.RefreshToken }, bob.AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, asBob.StatusCode); // silent, reveals nothing
        Assert.NotEqual(ana.RefreshToken, (await RefreshAsync(ana.RefreshToken)).RefreshToken); // Ana's session still works
    }

    private async Task<Tokens> LoginAsync(string email = Email)
    {
        using var response = await PostAsync("login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Tokens>(Ct))!;
    }

    private async Task<Tokens> RefreshAsync(string refreshToken)
    {
        using var response = await PostAsync("refresh", new { refreshToken });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Tokens>(Ct))!;
    }

    private Task<HttpResponseMessage> PostAsync(string action, object body, string? accessToken = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/v1/auth/{action}", UriKind.Relative))
        {
            Content = JsonContent.Create(body),
        };
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return SendAndDisposeRequestAsync(request);
    }

    private Task<HttpResponseMessage> GetMeAsync(string? accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/users/me", UriKind.Relative));
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return SendAndDisposeRequestAsync(request);
    }

    private async Task<HttpResponseMessage> SendAndDisposeRequestAsync(HttpRequestMessage request)
    {
        using (request)
        {
            return await _client.SendAsync(request, Ct);
        }
    }

    /// <summary>Correct issuer, audience and claims, but signed by someone who does not know our key.</summary>
    private static string CreateTokenSignedWith(byte[] key) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "cloudtask-api",
            Audience = "cloudtask-clients",
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = Guid.CreateVersion7().ToString() },
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256),
        });

    /// <summary>The classic "alg: none" attack: a token with no signature at all.</summary>
    private static string CreateUnsignedToken()
    {
        static string Encode(string json) => Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(json));
        var exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        return $"{Encode("""{"alg":"none","typ":"JWT"}""")}.{Encode($$"""{"sub":"{{Guid.CreateVersion7()}}","iss":"cloudtask-api","aud":"cloudtask-clients","exp":{{exp}}}""")}.";
    }

    private sealed record Tokens(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt, string TokenType);
}