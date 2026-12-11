using CloudTask.Domain.Organizations;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudTask.Infrastructure.Persistence.Configurations;

internal sealed class TaskItemConfiguration : IEntityTypeConfiguration<TaskItem>
{
    /// <summary>Name of the shadow concurrency token mapped to PostgreSQL's <c>xmin</c> system column.</summary>
    public const string VersionProperty = "Version";

    public void Configure(EntityTypeBuilder<TaskItem> builder)
    {
        builder.ToTable("tasks");
        builder.HasKey(task => task.Id);

        builder.Property(task => task.Title).HasMaxLength(TaskItem.TitleMaxLength);
        builder.Property(task => task.Description).HasMaxLength(TaskItem.DescriptionMaxLength);
        builder.Property(task => task.Status).HasConversion<short>();
        builder.Property(task => task.Priority).HasConversion<short>();
        builder.Ignore(task => task.PendingActivity);

        // Optimistic concurrency: xmin changes on every update, so a stale write fails
        // with DbUpdateConcurrencyException instead of silently overwriting someone else's change.
        builder.Property<uint>(VersionProperty).IsRowVersion();

        // The task's project must belong to the same organization.
        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(task => new { task.ProjectId, task.OrganizationId })
            .HasPrincipalKey(project => new { project.Id, project.OrganizationId })
            .OnDelete(DeleteBehavior.Cascade);

        // The assignee must be a member of the same organization. While a task is assigned to a
        // user, that membership cannot be deleted (the application unassigns first).
        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(task => new { task.OrganizationId, task.AssigneeId })
            .HasPrincipalKey(membership => new { membership.OrganizationId, membership.UserId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(task => new { task.OrganizationId, task.ProjectId, task.Status });
        builder.HasIndex(task => new { task.OrganizationId, task.AssigneeId });
        builder.HasIndex(task => new { task.OrganizationId, task.DueDate });
    }
}