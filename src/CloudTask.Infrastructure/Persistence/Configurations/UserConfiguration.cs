using CloudTask.Domain.Users;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CloudTask.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");
        builder.HasKey(user => user.Id);

        // citext = case-insensitive text: uniqueness holds even if a non-normalized email slips in.
        builder.Property(user => user.Email).HasColumnType("citext").HasMaxLength(User.EmailMaxLength);
        builder.HasIndex(user => user.Email).IsUnique();

        builder.Property(user => user.PasswordHash).HasMaxLength(1000);
        builder.Property(user => user.DisplayName).HasMaxLength(User.DisplayNameMaxLength);
    }
}