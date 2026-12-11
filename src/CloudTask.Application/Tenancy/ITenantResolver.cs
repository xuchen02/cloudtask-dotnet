namespace CloudTask.Application.Tenancy;

public interface ITenantResolver
{
    /// <summary>
    /// Sets the tenant context if <paramref name="userId"/> is a member of <paramref name="organizationId"/>.
    /// Returns false otherwise; callers answer 404 so the existence of other organizations is not revealed.
    /// </summary>
    Task<bool> TryResolveAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken);
}