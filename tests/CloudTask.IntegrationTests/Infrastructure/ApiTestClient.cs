using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace CloudTask.IntegrationTests.Infrastructure;

/// <summary>Small helper for endpoint tests: sign users up and call the API as one of them.</summary>
internal sealed class ApiTestClient(HttpClient client)
{
    public const string Password = "correct horse battery";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Registers and logs in a user; returns their access token.</summary>
    public async Task<string> SignUpAsync(string email)
    {
        using (var registered = await SendAsync(HttpMethod.Post, "/api/v1/auth/register", null, new { email, password = Password, displayName = email.Split('@')[0] }))
        {
            Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        }

        using var login = await SendAsync(HttpMethod.Post, "/api/v1/auth/login", null, new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (await login.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("accessToken").GetString()!;
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? accessToken, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request, Ct);
    }

    /// <summary>Sends a request, asserts the status code and returns the JSON body (if any).</summary>
    public async Task<JsonElement> ExpectAsync(HttpStatusCode expected, HttpMethod method, string path, string? accessToken, object? body = null)
    {
        using var response = await SendAsync(method, path, accessToken, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == response.StatusCode, $"{method} {path}: expected {(int)expected}, got {(int)response.StatusCode}. Body: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
}