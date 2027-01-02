using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGmailSentinelDigest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PendingSummary",
                table: "sentinel_decisions",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_sentinel_decisions_pending_digest",
                table: "sentinel_decisions",
                columns: new[] { "SentinelId", "DecidedAt" },
                filter: "\"PendingSummary\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_sentinel_decisions_pending_digest",
                table: "sentinel_decisions");

            migrationBuilder.DropColumn(
                name: "PendingSummary",
                table: "sentinel_decisions");
        }
    }
}
