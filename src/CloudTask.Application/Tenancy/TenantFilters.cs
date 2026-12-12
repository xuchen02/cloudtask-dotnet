namespace CloudTask.Application.Tenancy;

public static class TenantFilters
{
    /// <summary>
    /// Name of the query filter that limits tenant-owned data to the current organization (ADR-011).
    /// Bypass it only with <c>IgnoreQueryFilters([TenantFilters.Name])</c> and a narrow, reviewed condition.
    /// </summary>
    public const string Name = "Tenant";
}