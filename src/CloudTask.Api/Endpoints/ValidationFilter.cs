using System.Text.Json;

using FluentValidation;

namespace CloudTask.Api.Endpoints;

/// <summary>
/// Runs the FluentValidation validator for <typeparamref name="TRequest"/> before the handler.
/// Invalid input never reaches the use case: the client gets 400 with errors per field (camelCase, like the JSON).
/// </summary>
internal sealed class ValidationFilter<TRequest>(IValidator<TRequest> validator) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.Arguments.OfType<TRequest>().FirstOrDefault();
        if (request is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "A request body is required.");
        }

        var result = await validator.ValidateAsync(request, context.HttpContext.RequestAborted);
        if (result.IsValid)
        {
            return await next(context);
        }

        var errors = result.Errors
            .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.PropertyName))
            .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).Distinct().ToArray());

        return TypedResults.ValidationProblem(errors);
    }
}

/// <summary>Marks an endpoint whose <see cref="RequestType"/> argument is validated (checked by a test over all endpoints).</summary>
public sealed record ValidatedRequestMetadata(Type RequestType);

internal static class ValidationEndpointExtensions
{
    /// <summary>
    /// Validates the <typeparamref name="TRequest"/> argument. Added per endpoint (not per group) so
    /// it runs after the group filters: tenant resolution (404) and role checks come first.
    /// </summary>
    public static RouteHandlerBuilder Validate<TRequest>(this RouteHandlerBuilder builder) =>
        builder
            .AddEndpointFilter<ValidationFilter<TRequest>>()
            .WithMetadata(new ValidatedRequestMetadata(typeof(TRequest)));
}