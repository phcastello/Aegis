// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Persistence;

internal static class MemoryModelConfiguration
{
    public static void ConfigureMemory(this ModelBuilder model)
    {
        model.Entity<MemoryActivityEvent>(e =>
        {
            e.ToTable("memory_activity_events", t =>
            {
                t.HasCheckConstraint("CK_memory_activity_kind", "\"Kind\" IN ('Used','Consulted','Created','Updated','Deleted')");
                t.HasCheckConstraint("CK_memory_activity_source", "\"Source\" IN ('AutomaticContext','ObservedContext','AutomaticExtraction','ExplicitTool')");
                t.HasCheckConstraint("CK_memory_activity_target", "\"TargetType\" IN ('MemoryRecord','MemoryRelation')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(30).IsRequired();
            e.Property(x => x.TargetType).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.DedupeKey).HasMaxLength(64).IsRequired();
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.UserMessageId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.DedupeKey).IsUnique();
            e.HasIndex(x => x.UserMessageId);
            e.HasIndex(x => x.ConversationId);
        });
        model.Entity<MemoryRecord>(e =>
        {
            e.ToTable("memory_records", t =>
            {
                t.HasCheckConstraint("CK_memory_content", "length(btrim(\"Content\")) > 0 OR \"ForgottenAt\" IS NOT NULL");
                t.HasCheckConstraint("CK_memory_revision", "\"Revision\" >= 1");
                t.HasCheckConstraint("CK_memory_validity", "\"ValidFrom\" IS NULL OR \"ValidUntil\" IS NULL OR \"ValidUntil\" > \"ValidFrom\"");
                t.HasCheckConstraint("CK_memory_supersession", "\"SupersededById\" IS NULL OR \"SupersededById\" <> \"Id\"");
                t.HasCheckConstraint("CK_memory_status", "\"Status\" IN ('Active','Superseded','Forgotten')");
                t.HasCheckConstraint("CK_memory_lifecycle", "(\"Status\" = 'Active' AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL AND \"ForgottenAt\" IS NULL) OR (\"Status\" = 'Superseded' AND \"SupersededAt\" IS NOT NULL AND \"SupersededById\" IS NOT NULL) OR (\"Status\" = 'Forgotten' AND \"ForgottenAt\" IS NOT NULL AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL)");
                t.HasCheckConstraint("CK_memory_claim_enums", "(\"Mode\" IS NULL OR \"Mode\" IN ('Actual','Intended')) AND (\"Certainty\" IS NULL OR \"Certainty\" IN ('Firm','Tentative')) AND (\"Basis\" IS NULL OR \"Basis\" IN ('Stated','Impression','Reported')) AND (\"TimePrecision\" IS NULL OR \"TimePrecision\" IN ('Exact','Approximate','Unknown'))");
                t.HasCheckConstraint("CK_memory_supersession_kind", "\"SupersessionKind\" IS NULL OR (\"SupersessionKind\" IN ('Correction','Revision') AND \"Status\" = 'Superseded')");
                t.HasCheckConstraint("CK_memory_forget_reason", "\"ForgetReason\" IS NULL OR \"ForgetReason\" IN ('OwnerRequest')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Content).HasMaxLength(MemoryText.MaxContentLength).IsRequired();
            e.Property(x => x.LineageId);
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Certainty).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Basis).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.TimePrecision).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.SupersessionKind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ForgetReason).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.AttributedText).HasMaxLength(MemoryText.MaxContentLength);
            e.Property(x => x.Condition).HasMaxLength(500);
            e.Property(x => x.TimeText).HasMaxLength(200);
            e.Property(x => x.ClaimIdentityHash).HasMaxLength(64);
            e.HasIndex(x => new { x.LineageId, x.Status });
            e.HasIndex(x => x.LineageId).IsUnique().HasFilter("\"Status\" = 'Active'").HasDatabaseName("IX_memory_records_LineageId_Active");
            e.HasIndex(x => x.ClaimIdentityHash).HasFilter("\"Status\" = 'Active'");
            e.Property(x => x.ContentHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.HasOne<MemoryRecord>().WithMany().HasForeignKey(x => x.SupersededById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ContentHash).HasFilter("\"Status\" = 'Active'");
            e.HasIndex(x => new { x.Status, x.CreatedAt });
        });
        model.Entity<MemoryEvidence>(e =>
        {
            e.ToTable("memory_evidence", t => t.HasCheckConstraint("CK_memory_source_kind", "\"SourceKind\" IN ('ExplicitMemoryRequest','UserStatement','ToolObservation','Inference')")); e.HasKey(x => x.Id);
            e.Property(x => x.SourceKind).HasConversion<string>().HasMaxLength(40).IsRequired();
            e.HasOne<MemoryRecord>().WithMany().HasForeignKey(x => x.MemoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.SourceConversationId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.SourceMessageId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.MemoryId);
            e.HasIndex(x => new { x.MemoryId, x.SourceKind, x.SourceMessageId }).IsUnique().HasFilter("\"SourceMessageId\" IS NOT NULL");
        });
        model.Entity<MemoryEntity>(e =>
        {
            e.ToTable("memory_entities", t =>
            {
                t.HasCheckConstraint("CK_memory_entity_name", "length(btrim(\"CanonicalName\")) > 0 AND length(btrim(\"NormalizedName\")) > 0");
                t.HasCheckConstraint("CK_memory_entity_revision", "\"Revision\" >= 1");
                t.HasCheckConstraint("CK_memory_entity_merge", "\"MergedIntoId\" IS NULL OR \"MergedIntoId\" <> \"Id\"");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.CanonicalName).HasMaxLength(200).IsRequired();
            e.Property(x => x.NormalizedName).HasMaxLength(200).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(40);
            e.HasOne<MemoryEntity>().WithMany().HasForeignKey(x => x.MergedIntoId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.NormalizedName, x.EntityType });
            e.HasIndex(x => x.IsOwner).IsUnique().HasFilter("\"IsOwner\"");
        });
        model.Entity<MemoryEntityAlias>(e =>
        {
            e.ToTable("memory_entity_aliases", t => t.HasCheckConstraint("CK_memory_alias_name", "length(btrim(\"Alias\")) > 0 AND length(btrim(\"NormalizedAlias\")) > 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Alias).HasMaxLength(200).IsRequired();
            e.Property(x => x.NormalizedAlias).HasMaxLength(200).IsRequired();
            e.HasOne<MemoryEntity>().WithMany().HasForeignKey(x => x.EntityId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.EntityId, x.NormalizedAlias }).IsUnique();
            e.HasIndex(x => x.NormalizedAlias);
        });
        model.Entity<MemoryRelation>(e =>
        {
            e.ToTable("memory_relations", t =>
            {
                t.HasCheckConstraint("CK_memory_relation_predicate", "\"Predicate\" ~ '^[A-Z][A-Z0-9]*(_[A-Z0-9]+)*$'");
                t.HasCheckConstraint("CK_memory_relation_revision", "\"Revision\" >= 1");
                t.HasCheckConstraint("CK_memory_relation_validity", "\"ValidFrom\" IS NULL OR \"ValidUntil\" IS NULL OR \"ValidUntil\" > \"ValidFrom\"");
                t.HasCheckConstraint("CK_memory_relation_supersession", "\"SupersededById\" IS NULL OR \"SupersededById\" <> \"Id\"");
                t.HasCheckConstraint("CK_memory_relation_status", "\"Status\" IN ('Active','Superseded','Forgotten')");
                t.HasCheckConstraint("CK_memory_relation_lifecycle", "(\"Status\" = 'Active' AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL AND \"ForgottenAt\" IS NULL) OR (\"Status\" = 'Superseded' AND \"SupersededAt\" IS NOT NULL AND \"SupersededById\" IS NOT NULL AND \"ForgottenAt\" IS NULL) OR (\"Status\" = 'Forgotten' AND \"ForgottenAt\" IS NOT NULL AND \"SupersededAt\" IS NULL AND \"SupersededById\" IS NULL)");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Predicate).HasMaxLength(80).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.HasOne<MemoryEntity>().WithMany().HasForeignKey(x => x.SubjectEntityId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<MemoryEntity>().WithMany().HasForeignKey(x => x.ObjectEntityId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<MemoryRelation>().WithMany().HasForeignKey(x => x.SupersededById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SubjectEntityId, x.Predicate, x.ObjectEntityId }).HasFilter("\"Status\" = 'Active'");
        });
        model.Entity<MemoryRelationEvidence>(e =>
        {
            e.ToTable("memory_relation_evidence");
            e.HasKey(x => new { x.RelationId, x.MemoryId });
            e.HasOne<MemoryRelation>().WithMany().HasForeignKey(x => x.RelationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<MemoryRecord>().WithMany().HasForeignKey(x => x.MemoryId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<MemoryParticipant>(e =>
        {
            e.ToTable("memory_participants", t =>
            {
                t.HasCheckConstraint("CK_memory_participant_link", "\"Link\" IN ('Resolved','Probable','Pending')");
                t.HasCheckConstraint("CK_memory_participant_resolved", "\"Link\" <> 'Resolved' OR \"EntityId\" IS NOT NULL");
                t.HasCheckConstraint("CK_memory_participant_role", "length(btrim(\"Role\")) > 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Role).HasMaxLength(40).IsRequired();
            e.Property(x => x.Mention).HasMaxLength(200);
            e.Property(x => x.NormalizedMention).HasMaxLength(200);
            e.Property(x => x.Quote).HasMaxLength(MemoryText.MaxContentLength);
            e.Property(x => x.Link).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.HasOne<MemoryRecord>().WithMany().HasForeignKey(x => x.ClaimId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<MemoryEntity>().WithMany().HasForeignKey(x => x.EntityId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ClaimId);
            e.HasIndex(x => x.EntityId);
            e.HasIndex(x => x.NormalizedMention).HasFilter("\"Link\" = 'Pending'");
        });
        model.Entity<MemoryClaimLink>(e =>
        {
            e.ToTable("memory_claim_links", t =>
            {
                t.HasCheckConstraint("CK_memory_claim_link_effect", "\"Effect\" IN ('Refines','Satisfies','PartlyRealizes','Postpones','Approaches','Realizes','RealizesOtherWay','Replaces','Abandons','Contradicts')");
                t.HasCheckConstraint("CK_memory_claim_link_self", "\"SourceClaimId\" <> \"TargetClaimId\"");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Effect).HasConversion<string>().HasMaxLength(30).IsRequired();
            e.HasOne<MemoryRecord>().WithMany().HasForeignKey(x => x.SourceClaimId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<MemoryRecord>().WithMany().HasForeignKey(x => x.TargetClaimId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.SourceClaimId);
            e.HasIndex(x => x.TargetClaimId);
        });
        model.Entity<MemoryRestriction>(e =>
        {
            e.ToTable("memory_restrictions", t =>
            {
                t.HasCheckConstraint("CK_memory_restriction_kind", "\"Kind\" IN ('DoNotLearn','DoNotMention','ConversationOnly','ForgetLimit')");
                t.HasCheckConstraint("CK_memory_restriction_entities", "cardinality(\"EntityIds\") > 0");
                t.HasCheckConstraint("CK_memory_restriction_limit", "\"Kind\" <> 'ForgetLimit' OR \"LimitAt\" IS NOT NULL");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.EntityIds).HasColumnType("uuid[]").IsRequired();
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.Kind);
        });
        model.Entity<MemoryContextExclusion>(e =>
        {
            e.ToTable("memory_context_exclusions", t => t.HasCheckConstraint("CK_memory_context_exclusion_reason", "length(btrim(\"Reason\")) > 0"));
            e.HasKey(x => x.MessageId);
            e.Property(x => x.Reason).HasMaxLength(40).IsRequired();
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MemoryProjectionJob>(e =>
        {
            e.ToTable("memory_projection_jobs", t =>
            {
                t.HasCheckConstraint("CK_memory_job_revision", "\"AggregateRevision\" >= 1");
                t.HasCheckConstraint("CK_memory_job_attempt", "\"Attempt\" >= 0");
                t.HasCheckConstraint("CK_memory_job_target", "\"ProjectionTarget\" IN ('Semantic','Graph')");
                t.HasCheckConstraint("CK_memory_job_aggregate", "\"AggregateType\" IN ('MemoryRecord','MemoryEntity','MemoryRelation')");
                t.HasCheckConstraint("CK_memory_job_operation", "\"Operation\" IN ('Upsert','Delete')");
                t.HasCheckConstraint("CK_memory_job_status", "\"Status\" IN ('Pending','Processing','Completed','Failed')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.ProjectionTarget).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.AggregateType).HasConversion<string>().HasMaxLength(30).IsRequired();
            e.Property(x => x.Operation).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.HasIndex(x => new { x.ProjectionTarget, x.AggregateType, x.AggregateId, x.AggregateRevision, x.Operation }).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextAttemptAt, x.CreatedAt });
        });
        model.Entity<MemoryExtractionJob>(e =>
        {
            e.ToTable("memory_extraction_jobs", t =>
            {
                t.HasCheckConstraint("CK_memory_extraction_status", "\"Status\" IN ('Pending','Processing','Completed','Failed','Suppressed','Held')");
                t.HasCheckConstraint("CK_memory_extraction_attempt", "\"Attempt\" >= 0");
                t.HasCheckConstraint("CK_memory_extraction_counts", "\"CandidatesCount\" >= 0 AND \"CreatedCount\" >= 0 AND \"ReinforcedCount\" >= 0 AND \"CorrectedCount\" >= 0 AND \"TransitionedCount\" >= 0 AND \"GraphMutationsCount\" >= 0 AND \"SkippedCount\" >= 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(100);
            e.Property(x => x.OutcomeJson).HasColumnType("jsonb");
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.UserMessageId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.UserMessageId).IsUnique().HasFilter("\"UserMessageId\" IS NOT NULL");
            e.HasIndex(x => new { x.Status, x.NextAttemptAt, x.CreatedAt });
        });
    }
}
