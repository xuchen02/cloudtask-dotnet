using CloudTask.Api.Auth;
using CloudTask.Application.Tenancy;

namespace CloudTask.Api.Tenancy;

/// <summary>
/// Runs before every <c>/organizations/{orgId}/...</c> endpoint: resolves the tenant from the route and the
/// caller's membership. Non-members and unknown organizations get the same 404, so the API never reveals
/// whether another organization exists (FR-11).
/// </summary>
internal sealed class TenantResolutionFilter(ITenantResolver resolver) : IEndpointFilter
{
    public const string RouteParameter = "orgId";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;

        if (httpContext.Request.RouteValues[RouteParameter] is not string raw || !Guid.TryParse(raw, out var organizationId)
            || !await resolver.TryResolveAsync(organizationId, httpContext.User.GetUserId(), httpContext.RequestAborted))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "The resource was not found.");
        }

        return await next(context);
    }
}