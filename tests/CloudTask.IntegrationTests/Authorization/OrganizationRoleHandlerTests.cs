using System.Security.Claims;

using CloudTask.Api.Auth;
using CloudTask.Domain.Organizations;
using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace CloudTask.IntegrationTests.Authorization;

/// <summary>
/// The role policy must fail closed: whenever it cannot tell which organization a request is
/// for, it denies as "not a member" (404), never lets the request through. Routing makes these
/// cases unreachable today ({orgId:guid}); a route mapped without it must still be safe.
/// </summary>
public sealed class OrganizationRoleHandlerTests(NoDatabaseApiFactory factory) : IClassFixture<NoDatabaseApiFactory>
{
    private const string NotAMember = "Not a member of the route organization.";

    // "(absent)" means the route has no orgId value at all.
    public static TheoryData<string> UnusableRouteValues => new() { "(absent)", "", "not-a-guid", "42" };

    [Theory]
    [MemberData(nameof(UnusableRouteValues))]
    public async Task WithoutAUsableOrganizationInTheRoute_ThePolicyDenies_AsNotAMember(string orgId)
    {
        using var scope = factory.Services.CreateScope();
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        if (orgId != "(absent)")
        {
            httpContext.Request.RouteValues[OrganizationPolicies.RouteParameter] = orgId;
        }

        var result = await Authorize(scope, httpContext);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Failure!.FailureReasons, r => r.Message == NotAMember);
    }

    [Fact]
    public async Task WithoutAnHttpRequest_ThePolicyDenies()
    {
        using var scope = factory.Services.CreateScope();

        var result = await Authorize(scope, resource: "not an HTTP context");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Failure!.FailureReasons, r => r.Message == NotAMember);
    }

    [Fact]
    public void AnUndefinedRole_HasNoPolicy() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => OrganizationPolicies.For((Role)99));

    private static Task<AuthorizationResult> Authorize(IServiceScope scope, object resource)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, Guid.CreateVersion7().ToString())], "Test"));
        return scope.ServiceProvider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, resource, OrganizationPolicies.Owner);
    }
}