using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TripItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "TripAutoRead",
                table: "owner_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "trip_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Trip = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Place = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Details = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    StartsLocal = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    EndsLocal = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    StartZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    EndZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LeadMinutes = table.Column<int>(type: "integer", nullable: false),
                    Cancelled = table.Column<bool>(type: "boolean", nullable: false),
                    Check = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OwnerEdited = table.Column<bool>(type: "boolean", nullable: false),
                    MailId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    MailThread = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    MailSender = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    MailAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PendingMailId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    PendingMailAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastNotice = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    NoticesJson = table.Column<string>(type: "text", nullable: true),
                    CloseNoticesAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_trip_items", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_trip_items_CloseNoticesAt",
                table: "trip_items",
                column: "CloseNoticesAt",
                filter: "\"CloseNoticesAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "trip_items");

            migrationBuilder.DropColumn(
                name: "TripAutoRead",
                table: "owner_preferences");
        }
    }
}
