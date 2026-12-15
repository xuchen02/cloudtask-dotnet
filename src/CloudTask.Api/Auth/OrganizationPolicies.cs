using CloudTask.Application.Tenancy;
using CloudTask.Domain.Organizations;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace CloudTask.Api.Auth;

/// <summary>
/// Per-organization authorization (#22): one named policy per role, evaluated against the caller's
/// membership in the organization named by the <c>{orgId}</c> route value. Evaluated by the
/// authorization middleware, before endpoint filters, model validation or handlers run.
/// </summary>
public static class OrganizationPolicies
{
    public const string RouteParameter = "orgId";

    public const string Viewer = "RequireViewer";
    public const string Member = "RequireMember";
    public const string Admin = "RequireAdmin";
    public const string Owner = "RequireOwner";

    public static string For(Role minimum) => minimum switch
    {
        Role.Viewer => Viewer,
        Role.Member => Member,
        Role.Admin => Admin,
        Role.Owner => Owner,
        _ => throw new ArgumentOutOfRangeException(nameof(minimum), minimum, "Unknown role."),
    };

    public static AuthorizationBuilder AddOrganizationPolicies(this AuthorizationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var role in Enum.GetValues<Role>())
        {
            builder.AddPolicy(For(role), policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new OrganizationRoleRequirement(role)));
        }

        return builder;
    }

    /// <summary>Requires at least <paramref name="minimum"/> in the route organization.</summary>
    public static TBuilder RequireOrganizationRole<TBuilder>(this TBuilder builder, Role minimum)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(For(minimum));
}

/// <summary>The caller must be a member of the route organization with at least <see cref="Minimum"/>.</summary>
public sealed record OrganizationRoleRequirement(Role Minimum) : IAuthorizationRequirement;

/// <summary>
/// Resolves the tenant (once per request) and compares roles. A non-member fails with
/// <see cref="NotAMemberReason"/>, which <see cref="OrganizationAuthorizationResultHandler"/> answers
/// with 404, so the API never reveals whether another organization exists (FR-11).
/// </summary>
internal sealed class OrganizationRoleHandler(ITenantResolver resolver, ITenantContext tenant)
    : AuthorizationHandler<OrganizationRoleRequirement>
{
    public const string NotAMemberReason = "Not a member of the route organization.";

    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, OrganizationRoleRequirement requirement)
    {
        if (context.Resource is not HttpContext httpContext
            || httpContext.Request.RouteValues[OrganizationPolicies.RouteParameter] is not string raw
            || !Guid.TryParse(raw, out var organizationId))
        {
            context.Fail(new AuthorizationFailureReason(this, NotAMemberReason));
            return;
        }

        var resolved = tenant.IsResolved && tenant.OrganizationId == organizationId
            || await resolver.TryResolveAsync(organizationId, context.User.GetUserId(), httpContext.RequestAborted);

        if (!resolved)
        {
            context.Fail(new AuthorizationFailureReason(this, NotAMemberReason));
        }
        else if (tenant.Role >= requirement.Minimum)
        {
            context.Succeed(requirement);
        }
    }
}

/// <summary>Turns "not a member" into 404 (identical to an unknown organization); insufficient roles stay 403.</summary>
internal sealed class OrganizationAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);

        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailureReasons.Any(r => r.Message == OrganizationRoleHandler.NotAMemberReason) == true)
        {
            // An empty 404: UseStatusCodePages writes the same Problem Details as for any unknown resource.
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}