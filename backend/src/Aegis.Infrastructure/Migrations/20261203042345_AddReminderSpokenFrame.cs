using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddReminderSpokenFrame : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SpokenFrame",
                table: "reminders",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SpokenFrame",
                table: "reminder_series",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SpokenFrame",
                table: "geographic_reminder_rules",
                type: "character varying(160)",
                maxLength: 160,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SpokenFrame",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "SpokenFrame",
                table: "reminder_series");

            migrationBuilder.DropColumn(
                name: "SpokenFrame",
                table: "geographic_reminder_rules");
        }
    }
}
