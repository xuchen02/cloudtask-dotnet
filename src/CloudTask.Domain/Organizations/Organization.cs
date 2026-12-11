using System.Text.RegularExpressions;

using CloudTask.Domain.Common;

namespace CloudTask.Domain.Organizations;

/// <summary>A tenant: the unit of data isolation in CloudTask.</summary>
public sealed partial class Organization : Entity
{
    public const int NameMaxLength = 100;
    public const int SlugMinLength = 3;
    public const int SlugMaxLength = 50;

    private Organization(string name, string slug, DateTimeOffset createdAt)
    {
        Name = name;
        Slug = slug;
        CreatedAt = createdAt;
    }

    public string Name { get; private set; }

    /// <summary>URL-friendly unique identifier, e.g. <c>acme-corp</c>.</summary>
    public string Slug { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Creates the organization together with the creator's <see cref="Role.Owner"/> membership,
    /// so an organization can never exist without an owner.
    /// </summary>
    public static (Organization Organization, Membership OwnerMembership) Create(
        string name, string slug, Guid creatorUserId, DateTimeOffset now)
    {
        var organization = new Organization(
            Guard.RequiredText(name, "Organization name", NameMaxLength),
            ValidateSlug(slug),
            now);

        var ownerMembership = Membership.CreateOwner(organization.Id, creatorUserId, now);

        return (organization, ownerMembership);
    }

    public void Rename(string name) =>
        Name = Guard.RequiredText(name, "Organization name", NameMaxLength);

    private static string ValidateSlug(string? slug)
    {
        var value = Guard.RequiredText(slug, "Slug", SlugMaxLength);

        return value.Length >= SlugMinLength && SlugPattern().IsMatch(value)
            ? value
            : throw new DomainException(
                $"Slug must be {SlugMinLength}-{SlugMaxLength} lower-case letters, digits or single hyphens (e.g. 'acme-corp').");
    }

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();
}