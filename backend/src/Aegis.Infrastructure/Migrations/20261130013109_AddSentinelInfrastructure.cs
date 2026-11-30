using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSentinelInfrastructure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sentinels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Objective = table.Column<string>(type: "text", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NextRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LeaseToken = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sentinels", x => x.Id);
                    table.CheckConstraint("ck_sentinels_interval", "\"IntervalMinutes\" > 0");
                    table.ForeignKey(
                        name: "FK_sentinels_conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "sentinel_decisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SentinelId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceKind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ObservationId = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ThreadKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Completion = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: true),
                    FactKey = table.Column<string>(type: "text", nullable: true),
                    MaterialKey = table.Column<string>(type: "text", nullable: true),
                    ReferenceUrl = table.Column<string>(type: "text", nullable: true),
                    RecheckAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RecheckEvidence = table.Column<string>(type: "text", nullable: true),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sentinel_decisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_sentinel_decisions_chat_messages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "chat_messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_sentinel_decisions_sentinels_SentinelId",
                        column: x => x.SentinelId,
                        principalTable: "sentinels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sentinel_source_states",
                columns: table => new
                {
                    SentinelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Cursor = table.Column<string>(type: "text", nullable: true),
                    LastSyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sentinel_source_states", x => new { x.SentinelId, x.Kind });
                    table.ForeignKey(
                        name: "FK_sentinel_source_states_sentinels_SentinelId",
                        column: x => x.SentinelId,
                        principalTable: "sentinels",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sentinel_decisions_MessageId",
                table: "sentinel_decisions",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_sentinel_decisions_SentinelId_DecidedAt",
                table: "sentinel_decisions",
                columns: new[] { "SentinelId", "DecidedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sentinel_decisions_SentinelId_RecheckAt",
                table: "sentinel_decisions",
                columns: new[] { "SentinelId", "RecheckAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sentinel_decisions_SentinelId_SourceKind_ObservationId",
                table: "sentinel_decisions",
                columns: new[] { "SentinelId", "SourceKind", "ObservationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sentinel_decisions_SentinelId_SourceKind_ThreadKey_DecidedAt",
                table: "sentinel_decisions",
                columns: new[] { "SentinelId", "SourceKind", "ThreadKey", "DecidedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sentinels_ConversationId",
                table: "sentinels",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_sentinels_Status_NextRunAt",
                table: "sentinels",
                columns: new[] { "Status", "NextRunAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sentinel_decisions");

            migrationBuilder.DropTable(
                name: "sentinel_source_states");

            migrationBuilder.DropTable(
                name: "sentinels");
        }
    }
}
