using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CloudTask.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddActivityFeedIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_activity_entries_organization_id_occurred_at",
                table: "activity_entries",
                columns: new[] { "organization_id", "occurred_at" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_activity_entries_organization_id_occurred_at",
                table: "activity_entries");
        }
    }
}
