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

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? accessToken, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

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
    public async Task<JsonElement> ExpectAsync(
        HttpStatusCode expected, HttpMethod method, string path, string? accessToken, object? body = null, string? ifMatch = null)
    {
        using var response = await SendAsync(method, path, accessToken, body, ifMatch);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == response.StatusCode, $"{method} {path}: expected {(int)expected}, got {(int)response.StatusCode}. Body: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>
    /// PATCHes a task the way a well-behaved client does: read its current version first, then send
    /// it as If-Match. When the caller cannot read the task (404), the PATCH goes without it.
    /// </summary>
    public async Task<JsonElement> PatchTaskAsync(HttpStatusCode expected, string taskPath, string? accessToken, object body)
    {
        using var current = await SendAsync(HttpMethod.Get, taskPath, accessToken);
        var etag = current.IsSuccessStatusCode ? current.Headers.ETag?.Tag : null;
        return await ExpectAsync(expected, HttpMethod.Patch, taskPath, accessToken, body, etag);
    }

    /// <summary>Signs up an owner and creates an organization; returns its id and the owner's token.</summary>
    public async Task<(Guid OrganizationId, string OwnerToken)> CreateOrganizationAsync(string ownerEmail, string slug)
    {
        var owner = await SignUpAsync(ownerEmail);
        var created = await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, "/api/v1/organizations", owner, new { name = slug, slug });
        return (created.GetProperty("id").GetGuid(), owner);
    }

    /// <summary>Signs a user up and has the owner add them with the given role; returns their token.</summary>
    public async Task<string> JoinAsync(Guid organizationId, string ownerToken, string email, string role)
    {
        var token = await SignUpAsync(email);
        await ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"/api/v1/organizations/{organizationId}/members", ownerToken, new { email, role });
        return token;
    }
}