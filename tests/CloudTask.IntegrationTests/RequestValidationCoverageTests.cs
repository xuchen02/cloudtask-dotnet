using System.Reflection;

using CloudTask.Api.Endpoints;
using CloudTask.Application;
using CloudTask.IntegrationTests.Infrastructure;

using FluentValidation;

using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.IntegrationTests;

/// <summary>
/// Guards #18 for endpoints that do not exist yet: every request or query object an endpoint
/// accepts must have a validator, and the endpoint must run it.
/// </summary>
public sealed class RequestValidationCoverageTests(NoDatabaseApiFactory factory) : IClassFixture<NoDatabaseApiFactory>
{
    private static readonly Assembly ApplicationAssembly = typeof(DependencyInjection).Assembly;

    [Fact]
    public void EveryRequestTypeAnEndpointAccepts_HasAValidator_AndTheEndpointRunsIt()
    {
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var checkedRequests = 0;
        var problems = new List<string>();

        foreach (var endpoint in endpoints)
        {
            var method = endpoint.Metadata.GetMetadata<MethodInfo>();
            var requestTypes = method?.GetParameters()
                .Select(p => p.ParameterType)
                .Where(t => t.Assembly == ApplicationAssembly && !t.Name.EndsWith("Handler", StringComparison.Ordinal))
                .ToList() ?? [];
            var validated = endpoint.Metadata.GetOrderedMetadata<ValidatedRequestMetadata>().Select(m => m.RequestType).ToHashSet();

            foreach (var type in requestTypes)
            {
                checkedRequests++;
                if (factory.Services.GetService(typeof(IValidator<>).MakeGenericType(type)) is null)
                {
                    problems.Add($"{endpoint.RoutePattern.RawText}: no IValidator<{type.Name}> is registered.");
                }

                if (!validated.Contains(type))
                {
                    problems.Add($"{endpoint.RoutePattern.RawText}: {type.Name} is not validated (add .Validate<{type.Name}>()).");
                }
            }
        }

        Assert.Empty(problems);
        Assert.True(checkedRequests >= 18, $"Only {checkedRequests} request parameters were found: is the endpoint scan still working?");
    }
}