using CloudTask.Api.Auth;
using CloudTask.Domain.Organizations;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests.Authorization;

/// <summary>
/// Pins the role matrix of docs/API.md to the real endpoints (#22). Changing a minimum role,
/// or adding an organization endpoint without one, fails here and must be a deliberate decision.
/// </summary>
public sealed class OrganizationPolicyMatrixTests(NoDatabaseApiFactory factory) : IClassFixture<NoDatabaseApiFactory>
{
    private const string Org = "/api/v1/organizations/{orgId:guid}";

    private static readonly Dictionary<string, Role> Expected = new()
    {
        [$"GET {Org}/"] = Role.Viewer,
        [$"PATCH {Org}/"] = Role.Admin,
        [$"DELETE {Org}/"] = Role.Owner,
        [$"GET {Org}/members/"] = Role.Viewer,
        [$"POST {Org}/members/"] = Role.Admin,
        [$"PATCH {Org}/members/{{userId:guid}}"] = Role.Admin,
        [$"DELETE {Org}/members/{{userId:guid}}"] = Role.Admin,
        [$"GET {Org}/projects/"] = Role.Viewer,
        [$"POST {Org}/projects/"] = Role.Member,
        [$"GET {Org}/projects/{{projectId:guid}}"] = Role.Viewer,
        [$"PATCH {Org}/projects/{{projectId:guid}}"] = Role.Member,
        [$"POST {Org}/projects/{{projectId:guid}}/archive"] = Role.Admin,
        [$"GET {Org}/tasks/"] = Role.Viewer,
        [$"POST {Org}/projects/{{projectId:guid}}/tasks"] = Role.Member,
        [$"GET {Org}/tasks/{{taskId:guid}}"] = Role.Viewer,
        [$"PATCH {Org}/tasks/{{taskId:guid}}"] = Role.Member,
        [$"PUT {Org}/tasks/{{taskId:guid}}/assignee"] = Role.Member,
        [$"DELETE {Org}/tasks/{{taskId:guid}}"] = Role.Admin,
        [$"GET {Org}/activity"] = Role.Viewer,
        [$"GET {Org}/projects/{{projectId:guid}}/activity"] = Role.Viewer,
        [$"GET {Org}/tasks/{{taskId:guid}}/activity"] = Role.Viewer,
    };

    [Fact]
    public void EveryOrganizationEndpoint_RequiresTheDocumentedMinimumRole()
    {
        var actual = new Dictionary<string, Role>();
        foreach (var endpoint in factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var route = endpoint.RoutePattern.RawText ?? "";
            if (!route.StartsWith(Org, StringComparison.Ordinal))
            {
                continue;
            }

            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).OfType<string>().ToList();
            var roles = Enum.GetValues<Role>().Where(r => policies.Contains(OrganizationPolicies.For(r))).ToList();
            Assert.True(roles.Count > 0, $"{route} has no organization role policy.");

            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
            {
                // Every policy must pass, so the strictest one is the effective minimum.
                actual[$"{method} {route}"] = roles.Max();
            }
        }

        Assert.Equal(Expected.OrderBy(e => e.Key), actual.OrderBy(e => e.Key));
    }

    [Theory]
    [InlineData(Role.Viewer, "RequireViewer")]
    [InlineData(Role.Member, "RequireMember")]
    [InlineData(Role.Admin, "RequireAdmin")]
    [InlineData(Role.Owner, "RequireOwner")]
    public void PolicyNames_MatchTheDocumentedNames(Role role, string name) =>
        Assert.Equal(name, OrganizationPolicies.For(role));
}