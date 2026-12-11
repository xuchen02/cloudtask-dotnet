using CloudTask.Application.Tenancy;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CloudTask.Infrastructure.Persistence;

/// <summary>
/// Lets <c>dotnet ef</c> create the context without starting the API.
/// <c>migrations add</c> never connects, so a placeholder is enough; <c>database update</c>
/// reads the real connection string from the <c>ConnectionStrings__CloudTask</c> environment variable.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string PlaceholderConnectionString = "Host=localhost;Database=cloudtask_design_time";

    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__CloudTask")
            ?? PlaceholderConnectionString;

        // Migrations do not query tenant data; an unresolved tenant context is enough.
        return new AppDbContext(AppDbContextOptions.Create(connectionString), new TenantContext());
    }
}