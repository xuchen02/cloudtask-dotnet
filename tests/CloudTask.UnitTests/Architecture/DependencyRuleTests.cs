using System.Reflection;

namespace CloudTask.UnitTests.Architecture;

/// <summary>
/// Guards the Clean Architecture dependency rule at the compiled-assembly level.
/// Project references already prevent most violations; these tests also catch
/// framework packages that must not leak into inner layers.
/// </summary>
public sealed class DependencyRuleTests
{
    public static TheoryData<string, string[]> ForbiddenDependencies => new()
    {
        {
            "CloudTask.Domain",
            ["CloudTask.Application", "CloudTask.Infrastructure", "CloudTask.Api", "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Npgsql"]
        },
        {
            "CloudTask.Application",
            ["CloudTask.Infrastructure", "CloudTask.Api", "Microsoft.AspNetCore", "Npgsql"]
        },
        {
            "CloudTask.Infrastructure",
            ["CloudTask.Api"]
        },
    };

    [Theory]
    [MemberData(nameof(ForbiddenDependencies))]
    public void Layer_DoesNotReferenceForbiddenAssemblies(string layer, string[] forbidden)
    {
        var referencedNames = Assembly.Load(layer)
            .GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty);

        var violations = referencedNames
            .Where(name => forbidden.Any(prefix => IsSameOrChild(name, prefix)))
            .ToList();

        Assert.Empty(violations);
    }

    private static bool IsSameOrChild(string assemblyName, string prefix) =>
        assemblyName == prefix || assemblyName.StartsWith(prefix + ".", StringComparison.Ordinal);
}