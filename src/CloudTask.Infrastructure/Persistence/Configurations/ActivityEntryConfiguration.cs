using System.Text.Json;

using CloudTask.Domain.ActivityLog;
using CloudTask.Domain.Organizations;
using CloudTask.Domain.Users;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudTask.Infrastructure.Persistence.Configurations;

internal sealed class ActivityEntryConfiguration : IEntityTypeConfiguration<ActivityEntry>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<ActivityEntry> builder)
    {
        builder.ToTable("activity_entries");
        builder.HasKey(entry => entry.Id);

        builder.Property(entry => entry.EntityType).HasConversion<string>().HasMaxLength(20);
        builder.Property(entry => entry.Action).HasConversion<string>().HasMaxLength(30);

        // The list of changed fields is stored as one jsonb document.
        builder.Property(entry => entry.Changes)
            .HasColumnType("jsonb")
            .HasConversion(
                changes => JsonSerializer.Serialize(changes, JsonOptions),
                json => JsonSerializer.Deserialize<List<FieldChange>>(json, JsonOptions) ?? new List<FieldChange>(),
                new ValueComparer<IReadOnlyList<FieldChange>>(
                    (left, right) => left!.SequenceEqual(right!),
                    changes => changes.Aggregate(0, (hash, change) => HashCode.Combine(hash, change)),
                    changes => changes.ToList()));

        // History of one entity, newest first.
        builder.HasIndex(entry => new { entry.OrganizationId, entry.EntityId, entry.OccurredAt })
            .IsDescending(false, false, true);

        // Organization feed, newest first.
        builder.HasIndex(entry => new { entry.OrganizationId, entry.OccurredAt })
            .IsDescending(false, true);

        builder.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(entry => entry.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(entry => entry.ActorId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}