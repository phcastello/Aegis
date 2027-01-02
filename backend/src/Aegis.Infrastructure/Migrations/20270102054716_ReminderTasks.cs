using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReminderTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DoneAt",
                table: "reminders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiredAt",
                table: "reminders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ItemsJson",
                table: "reminders",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReturnAt",
                table: "reminders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Returns",
                table: "reminders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SeenAt",
                table: "reminders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Urgent",
                table: "reminders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "WaitLabel",
                table: "reminders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WaitRuleId",
                table: "reminders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WakeAt",
                table: "reminders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WakeChecks",
                table: "reminders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HabitAskedAt",
                table: "reminder_series",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ItemsJson",
                table: "reminder_series",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Urgent",
                table: "reminder_series",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "DelayMinutes",
                table: "geographic_reminder_rules",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ItemsJson",
                table: "geographic_reminder_rules",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NotBefore",
                table: "geographic_reminder_rules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReminderId",
                table: "geographic_reminder_rules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Urgent",
                table: "geographic_reminder_rules",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_reminders_ReturnAt",
                table: "reminders",
                column: "ReturnAt",
                filter: "\"ReturnAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_reminders_WaitRuleId",
                table: "reminders",
                column: "WaitRuleId",
                filter: "\"WaitRuleId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_reminders_WakeAt",
                table: "reminders",
                column: "WakeAt",
                filter: "\"WakeAt\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_reminders_geographic_reminder_rules_WaitRuleId",
                table: "reminders",
                column: "WaitRuleId",
                principalTable: "geographic_reminder_rules",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_reminders_geographic_reminder_rules_WaitRuleId",
                table: "reminders");

            migrationBuilder.DropIndex(
                name: "IX_reminders_ReturnAt",
                table: "reminders");

            migrationBuilder.DropIndex(
                name: "IX_reminders_WaitRuleId",
                table: "reminders");

            migrationBuilder.DropIndex(
                name: "IX_reminders_WakeAt",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "DoneAt",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "ExpiredAt",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "ItemsJson",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "ReturnAt",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "Returns",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "SeenAt",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "Urgent",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "WaitLabel",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "WaitRuleId",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "WakeAt",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "WakeChecks",
                table: "reminders");

            migrationBuilder.DropColumn(
                name: "HabitAskedAt",
                table: "reminder_series");

            migrationBuilder.DropColumn(
                name: "ItemsJson",
                table: "reminder_series");

            migrationBuilder.DropColumn(
                name: "Urgent",
                table: "reminder_series");

            migrationBuilder.DropColumn(
                name: "DelayMinutes",
                table: "geographic_reminder_rules");

            migrationBuilder.DropColumn(
                name: "ItemsJson",
                table: "geographic_reminder_rules");

            migrationBuilder.DropColumn(
                name: "NotBefore",
                table: "geographic_reminder_rules");

            migrationBuilder.DropColumn(
                name: "ReminderId",
                table: "geographic_reminder_rules");

            migrationBuilder.DropColumn(
                name: "Urgent",
                table: "geographic_reminder_rules");
        }
    }
}
