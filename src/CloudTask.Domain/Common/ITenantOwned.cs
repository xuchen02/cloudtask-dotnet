namespace CloudTask.Domain.Common;

/// <summary>
/// Marks data that belongs to exactly one organization (tenant).
/// Infrastructure uses this marker to apply tenant query filters automatically.
/// </summary>
public interface ITenantOwned
{
    Guid OrganizationId { get; }
}