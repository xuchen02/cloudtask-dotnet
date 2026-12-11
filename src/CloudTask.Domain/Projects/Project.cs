using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Common;

namespace CloudTask.Domain.Projects;

/// <summary>A group of tasks inside an organization. Projects are archived, never deleted.</summary>
public sealed class Project : TrackedTenantEntity
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 2000;

    private Project(Guid organizationId, string name, string? description, Guid createdBy, DateTimeOffset createdAt)
        : base(organizationId)
    {
        Name = name;
        Description = description;
        CreatedBy = createdBy;
        CreatedAt = createdAt;
    }

    public string Name { get; private set; }

    public string? Description { get; private set; }

    public bool IsArchived { get; private set; }

    public Guid CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    protected override ActivityEntityType ActivityEntityType => ActivityEntityType.Project;

    public static Project Create(Guid organizationId, string name, string? description, Guid actorId, DateTimeOffset now)
    {
        var project = new Project(
            organizationId,
            Guard.RequiredText(name, "Project name", NameMaxLength),
            Guard.OptionalText(description, "Description", DescriptionMaxLength),
            Guard.NotEmpty(actorId, "Actor"),
            now);

        project.RecordActivity(actorId, ActivityAction.Created, now, new FieldChange(nameof(Name), null, project.Name));
        return project;
    }

    public void UpdateDetails(string name, string? description, Guid actorId, DateTimeOffset now)
    {
        EnsureNotArchived();

        var newName = Guard.RequiredText(name, "Project name", NameMaxLength);
        var newDescription = Guard.OptionalText(description, "Description", DescriptionMaxLength);

        var changes = new List<FieldChange>();
        if (newName != Name)
        {
            changes.Add(new FieldChange(nameof(Name), Name, newName));
        }

        if (newDescription != Description)
        {
            changes.Add(new FieldChange(nameof(Description), Description, newDescription));
        }

        if (changes.Count == 0)
        {
            return;
        }

        Name = newName;
        Description = newDescription;
        RecordActivity(actorId, ActivityAction.Updated, now, [.. changes]);
    }

    /// <summary>Archiving is idempotent: archiving an archived project changes nothing.</summary>
    public void Archive(Guid actorId, DateTimeOffset now)
    {
        if (IsArchived)
        {
            return;
        }

        IsArchived = true;
        RecordActivity(actorId, ActivityAction.Archived, now);
    }

    internal void EnsureNotArchived()
    {
        if (IsArchived)
        {
            throw new DomainException("The project is archived and cannot be modified.");
        }
    }
}