using CloudTask.Application.Users;

using Microsoft.AspNetCore.Http.HttpResults;

namespace CloudTask.Api.Endpoints;

internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/v1/auth").WithTags("Auth");

        auth.MapPost("/register", RegisterAsync)
            .AddEndpointFilter<ValidationFilter<RegisterUserRequest>>()
            .WithName("Register");

        return app;
    }

    private static async Task<Created<UserResponse>> RegisterAsync(
        RegisterUserRequest request,
        RegisterUserHandler handler,
        CancellationToken cancellationToken)
    {
        var user = await handler.HandleAsync(request, cancellationToken);
        return TypedResults.Created("/api/v1/users/me", user);
    }
}