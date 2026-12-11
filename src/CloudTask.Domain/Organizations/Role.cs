namespace CloudTask.Domain.Organizations;

/// <summary>
/// Role of a user inside one organization. Values are ordered by privilege,
/// so "at least Member" can be checked with a comparison.
/// </summary>
public enum Role
{
    Viewer = 0,
    Member = 1,
    Admin = 2,
    Owner = 3,
}