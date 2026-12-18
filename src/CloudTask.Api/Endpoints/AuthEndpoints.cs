using System.Security.Claims;

using CloudTask.Api.Auth;
using CloudTask.Api.Security;
using CloudTask.Application.Auth;
using CloudTask.Application.Users;

using Microsoft.AspNetCore.Http.HttpResults;

namespace CloudTask.Api.Endpoints;

internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        // Anonymous and password-handling: rate limited per client IP (NFR-1, #23).
        var auth = app.MapGroup("/api/v1/auth").WithTags("Auth").RequireRateLimiting(AuthRateLimiting.Policy);

        auth.MapPost("/register", RegisterAsync)
            .Validate<RegisterUserRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .AllowAnonymous()
            .WithName("Register");

        auth.MapPost("/login", LoginAsync)
            .Validate<LoginRequest>()
            .AllowAnonymous()
            .WithName("Login");

        auth.MapPost("/refresh", RefreshAsync)
            .Validate<RefreshRequest>()
            .AllowAnonymous()
            .WithName("Refresh");

        // Requires a valid access token (fallback policy), so only the owner can end their session.
        auth.MapPost("/logout", LogoutAsync)
            .Validate<LogoutRequest>()
            .WithName("Logout");

        app.MapGet("/api/v1/users/me", GetCurrentUserAsync)
            .WithTags("Users")
            .WithName("GetCurrentUser");

        return app;
    }

    private static async Task<Created<UserResponse>> RegisterAsync(
        RegisterUserRequest request, RegisterUserHandler handler, CancellationToken cancellationToken)
    {
        var user = await handler.HandleAsync(request, cancellationToken);
        return TypedResults.Created("/api/v1/users/me", user);
    }

    private static async Task<Ok<AuthTokensResponse>> LoginAsync(
        LoginRequest request, LoginHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));

    private static async Task<Ok<AuthTokensResponse>> RefreshAsync(
        RefreshRequest request, RefreshHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(request, cancellationToken));

    private static async Task<NoContent> LogoutAsync(
        LogoutRequest request, ClaimsPrincipal user, LogoutHandler handler, CancellationToken cancellationToken)
    {
        await handler.HandleAsync(user.GetUserId(), request, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<UserResponse>> GetCurrentUserAsync(
        ClaimsPrincipal user, GetCurrentUserHandler handler, CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(user.GetUserId(), cancellationToken));
}