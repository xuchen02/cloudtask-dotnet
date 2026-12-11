using System.Net.Http.Headers;

using CloudTask.Application.Abstractions;
using CloudTask.Domain.Users;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Infrastructure;

internal static class AuthTestExtensions
{
    /// <summary>
    /// A valid access token from the API's own token service, for tests that need "some authenticated caller"
    /// but do not care who (the user is not stored).
    /// </summary>
    public static string CreateAccessToken(this WebApplicationFactory<Program> factory, User? user = null)
    {
        var tokens = factory.Services.GetRequiredService<ITokenService>();
        return tokens.CreateAccessToken(user ?? User.Register("someone@example.com", "not-a-real-hash", "Someone", DateTimeOffset.UtcNow)).Token;
    }

    public static HttpClient CreateAuthenticatedClient(this WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateAccessToken());
        return client;
    }
}