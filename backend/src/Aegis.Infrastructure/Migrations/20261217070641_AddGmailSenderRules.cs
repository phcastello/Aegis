using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGmailSenderRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SenderAddress",
                table: "sentinel_decisions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SenderAddress",
                table: "pending_email_actions",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "gmail_sender_rules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SenderAddress = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gmail_sender_rules", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_gmail_sender_rules_SenderAddress",
                table: "gmail_sender_rules",
                column: "SenderAddress",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "gmail_sender_rules");

            migrationBuilder.DropColumn(
                name: "SenderAddress",
                table: "sentinel_decisions");

            migrationBuilder.DropColumn(
                name: "SenderAddress",
                table: "pending_email_actions");
        }
    }
}
