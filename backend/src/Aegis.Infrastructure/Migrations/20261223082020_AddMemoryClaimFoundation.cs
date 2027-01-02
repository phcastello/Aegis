using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aegis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMemoryClaimFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_content",
                table: "memory_records");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_lifecycle",
                table: "memory_records");

            migrationBuilder.AddColumn<Guid>(
                name: "AttributedEntityId",
                table: "memory_records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AttributedText",
                table: "memory_records",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Basis",
                table: "memory_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Certainty",
                table: "memory_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClaimIdentityHash",
                table: "memory_records",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Condition",
                table: "memory_records",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ForgetReason",
                table: "memory_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastConfirmedAt",
                table: "memory_records",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LineageId",
                table: "memory_records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Mode",
                table: "memory_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupersessionKind",
                table: "memory_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimePrecision",
                table: "memory_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TimeText",
                table: "memory_records",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsOwner",
                table: "memory_entities",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MergedAt",
                table: "memory_entities",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MergedIntoId",
                table: "memory_entities",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "memory_claim_links",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceClaimId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetClaimId = table.Column<Guid>(type: "uuid", nullable: false),
                    Effect = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_memory_claim_links", x => x.Id);
                    table.CheckConstraint("CK_memory_claim_link_effect", "\"Effect\" IN ('Refines','Satisfies','PartlyRealizes','Postpones','Approaches','Realizes','RealizesOtherWay','Replaces','Abandons','Contradicts')");
                    table.CheckConstraint("CK_memory_claim_link_self", "\"SourceClaimId\" <> \"TargetClaimId\"");
                    table.ForeignKey(
                        name: "FK_memory_claim_links_memory_records_SourceClaimId",
                        column: x => x.SourceClaimId,
                        principalTable: "memory_records",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_memory_claim_links_memory_records_TargetClaimId",
                        column: x => x.TargetClaimId,
                        principalTable: "memory_records",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "memory_context_exclusions",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_memory_context_exclusions", x => x.MessageId);
                    table.CheckConstraint("CK_memory_context_exclusion_reason", "length(btrim(\"Reason\")) > 0");
                    table.ForeignKey(
                        name: "FK_memory_context_exclusions_chat_messages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "chat_messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "memory_participants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ClaimId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: true),
                    Role = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Mention = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    NormalizedMention = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Quote = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SupportMessageId = table.Column<Guid>(type: "uuid", nullable: true),
                    Link = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_memory_participants", x => x.Id);
                    table.CheckConstraint("CK_memory_participant_link", "\"Link\" IN ('Resolved','Probable','Pending')");
                    table.CheckConstraint("CK_memory_participant_resolved", "\"Link\" <> 'Resolved' OR \"EntityId\" IS NOT NULL");
                    table.CheckConstraint("CK_memory_participant_role", "length(btrim(\"Role\")) > 0");
                    table.ForeignKey(
                        name: "FK_memory_participants_memory_entities_EntityId",
                        column: x => x.EntityId,
                        principalTable: "memory_entities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_memory_participants_memory_records_ClaimId",
                        column: x => x.ClaimId,
                        principalTable: "memory_records",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "memory_restrictions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EntityIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uuid", nullable: true),
                    LimitAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_memory_restrictions", x => x.Id);
                    table.CheckConstraint("CK_memory_restriction_entities", "cardinality(\"EntityIds\") > 0");
                    table.CheckConstraint("CK_memory_restriction_kind", "\"Kind\" IN ('DoNotLearn','DoNotMention','ConversationOnly','ForgetLimit')");
                    table.CheckConstraint("CK_memory_restriction_limit", "\"Kind\" <> 'ForgetLimit' OR \"LimitAt\" IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_memory_restrictions_conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_memory_records_ClaimIdentityHash",
                table: "memory_records",
                column: "ClaimIdentityHash",
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_memory_records_LineageId_Active",
                table: "memory_records",
                column: "LineageId",
                unique: true,
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_memory_records_LineageId_Status",
                table: "memory_records",
                columns: new[] { "LineageId", "Status" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_claim_enums",
                table: "memory_records",
                sql: "(\"Mode\" IS NULL OR \"Mode\" IN ('Actual','Intended')) AND (\"Certainty\" IS NULL OR \"Certainty\" IN ('Firm','Tentative')) AND (\"Basis\" IS NULL OR \"Basis\" IN ('Stated','Impression','Reported')) AND (\"TimePrecision\" IS NULL OR \"TimePrecision\" IN ('Exact','Approximate','Unknown'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_content",
                table: "memory_records",
                sql: "length(btrim(\"Content\")) > 0 OR \"ForgottenAt\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_forget_reason",
                table: "memory_records",
                sql: "\"ForgetReason\" IS NULL OR \"ForgetReason\" IN ('OwnerRequest')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_lifecycle",
                table: "memory_records",
                sql: "(\"Status\" = 'Active' AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL AND \"ForgottenAt\" IS NULL) OR (\"Status\" = 'Superseded' AND \"SupersededAt\" IS NOT NULL AND \"SupersededById\" IS NOT NULL) OR (\"Status\" = 'Forgotten' AND \"ForgottenAt\" IS NOT NULL AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_supersession_kind",
                table: "memory_records",
                sql: "\"SupersessionKind\" IS NULL OR (\"SupersessionKind\" IN ('Correction','Revision') AND \"Status\" = 'Superseded')");

            migrationBuilder.CreateIndex(
                name: "IX_memory_entities_IsOwner",
                table: "memory_entities",
                column: "IsOwner",
                unique: true,
                filter: "\"IsOwner\"");

            migrationBuilder.CreateIndex(
                name: "IX_memory_entities_MergedIntoId",
                table: "memory_entities",
                column: "MergedIntoId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_entity_merge",
                table: "memory_entities",
                sql: "\"MergedIntoId\" IS NULL OR \"MergedIntoId\" <> \"Id\"");

            migrationBuilder.CreateIndex(
                name: "IX_memory_claim_links_SourceClaimId",
                table: "memory_claim_links",
                column: "SourceClaimId");

            migrationBuilder.CreateIndex(
                name: "IX_memory_claim_links_TargetClaimId",
                table: "memory_claim_links",
                column: "TargetClaimId");

            migrationBuilder.CreateIndex(
                name: "IX_memory_participants_ClaimId",
                table: "memory_participants",
                column: "ClaimId");

            migrationBuilder.CreateIndex(
                name: "IX_memory_participants_EntityId",
                table: "memory_participants",
                column: "EntityId");

            migrationBuilder.CreateIndex(
                name: "IX_memory_participants_NormalizedMention",
                table: "memory_participants",
                column: "NormalizedMention",
                filter: "\"Link\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_memory_restrictions_ConversationId",
                table: "memory_restrictions",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_memory_restrictions_Kind",
                table: "memory_restrictions",
                column: "Kind");

            migrationBuilder.AddForeignKey(
                name: "FK_memory_entities_memory_entities_MergedIntoId",
                table: "memory_entities",
                column: "MergedIntoId",
                principalTable: "memory_entities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_memory_entities_memory_entities_MergedIntoId",
                table: "memory_entities");

            migrationBuilder.DropTable(
                name: "memory_claim_links");

            migrationBuilder.DropTable(
                name: "memory_context_exclusions");

            migrationBuilder.DropTable(
                name: "memory_participants");

            migrationBuilder.DropTable(
                name: "memory_restrictions");

            migrationBuilder.DropIndex(
                name: "IX_memory_records_ClaimIdentityHash",
                table: "memory_records");

            migrationBuilder.DropIndex(
                name: "IX_memory_records_LineageId_Active",
                table: "memory_records");

            migrationBuilder.DropIndex(
                name: "IX_memory_records_LineageId_Status",
                table: "memory_records");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_claim_enums",
                table: "memory_records");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_content",
                table: "memory_records");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_forget_reason",
                table: "memory_records");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_lifecycle",
                table: "memory_records");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_supersession_kind",
                table: "memory_records");

            migrationBuilder.DropIndex(
                name: "IX_memory_entities_IsOwner",
                table: "memory_entities");

            migrationBuilder.DropIndex(
                name: "IX_memory_entities_MergedIntoId",
                table: "memory_entities");

            migrationBuilder.DropCheckConstraint(
                name: "CK_memory_entity_merge",
                table: "memory_entities");

            migrationBuilder.DropColumn(
                name: "AttributedEntityId",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "AttributedText",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "Basis",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "Certainty",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "ClaimIdentityHash",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "Condition",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "ForgetReason",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "LastConfirmedAt",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "LineageId",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "Mode",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "SupersessionKind",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "TimePrecision",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "TimeText",
                table: "memory_records");

            migrationBuilder.DropColumn(
                name: "IsOwner",
                table: "memory_entities");

            migrationBuilder.DropColumn(
                name: "MergedAt",
                table: "memory_entities");

            migrationBuilder.DropColumn(
                name: "MergedIntoId",
                table: "memory_entities");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_content",
                table: "memory_records",
                sql: "length(btrim(\"Content\")) > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_memory_lifecycle",
                table: "memory_records",
                sql: "(\"Status\" = 'Active' AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL AND \"ForgottenAt\" IS NULL) OR (\"Status\" = 'Superseded' AND \"SupersededAt\" IS NOT NULL AND \"SupersededById\" IS NOT NULL AND \"ForgottenAt\" IS NULL) OR (\"Status\" = 'Forgotten' AND \"ForgottenAt\" IS NOT NULL AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL)");
        }
    }
}
