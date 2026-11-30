using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGeneralGmailSentinel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "EndsAt",
                table: "sentinels",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsGeneral",
                table: "sentinels",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "RecheckedObservationId",
                table: "sentinel_decisions",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_sentinels_IsGeneral",
                table: "sentinels",
                column: "IsGeneral",
                unique: true,
                filter: "\"IsGeneral\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_sentinel_decisions_SourceKind_ThreadKey",
                table: "sentinel_decisions",
                columns: new[] { "SourceKind", "ThreadKey" },
                filter: "\"Outcome\" = 'notified'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sentinels_legacy_active",
                table: "sentinels",
                sql: "\"Status\" <> 'active' OR (NOT \"IsGeneral\" AND \"EndsAt\" IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_sentinels_legacy_active",
                table: "sentinels");

            migrationBuilder.DropIndex(
                name: "IX_sentinels_IsGeneral",
                table: "sentinels");

            migrationBuilder.DropIndex(
                name: "IX_sentinel_decisions_SourceKind_ThreadKey",
                table: "sentinel_decisions");

            migrationBuilder.DropColumn(
                name: "EndsAt",
                table: "sentinels");

            migrationBuilder.DropColumn(
                name: "IsGeneral",
                table: "sentinels");

            migrationBuilder.DropColumn(
                name: "RecheckedObservationId",
                table: "sentinel_decisions");
        }
    }
}
