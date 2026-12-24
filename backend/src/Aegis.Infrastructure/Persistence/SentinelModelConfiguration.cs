// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Persistence;

internal static class SentinelModelConfiguration
{
    public static void ConfigureSentinels(this ModelBuilder model)
    {
        model.Entity<Sentinel>(entity =>
        {
            entity.ToTable("sentinels", table =>
            {
                table.HasCheckConstraint("ck_sentinels_interval", "\"IntervalMinutes\" > 0");
                table.HasCheckConstraint("ck_sentinels_legacy_active", "\"Status\" <> 'active' OR (NOT \"IsGeneral\" AND \"EndsAt\" IS NULL)");
            });
            entity.HasKey(sentinel => sentinel.Id);
            entity.Property(sentinel => sentinel.Status).HasMaxLength(32);
            entity.Property(sentinel => sentinel.Revision).IsConcurrencyToken();
            entity.HasIndex(sentinel => new { sentinel.Status, sentinel.NextRunAt });
            entity.HasIndex(sentinel => sentinel.IsGeneral).IsUnique().HasFilter("\"IsGeneral\" = TRUE");
            entity.HasOne<Conversation>().WithMany()
                .HasForeignKey(sentinel => sentinel.ConversationId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<SentinelSourceState>(entity =>
        {
            entity.ToTable("sentinel_source_states");
            entity.HasKey(source => new { source.SentinelId, source.Kind });
            entity.Property(source => source.Kind).HasMaxLength(64);
            entity.HasOne<Sentinel>().WithMany()
                .HasForeignKey(source => source.SentinelId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<SentinelDecision>(entity =>
        {
            entity.ToTable("sentinel_decisions");
            entity.HasKey(decision => decision.Id);
            entity.Property(decision => decision.SourceKind).HasMaxLength(64);
            entity.Property(decision => decision.ObservationId).HasMaxLength(512);
            entity.Property(decision => decision.RecheckedObservationId).HasMaxLength(512);
            entity.Property(decision => decision.ThreadKey).HasMaxLength(512);
            entity.Property(decision => decision.Outcome).HasMaxLength(32);
            entity.Property(decision => decision.Completion).HasMaxLength(16);
            entity.Property(decision => decision.PendingSummary).HasMaxLength(400);
            entity.HasIndex(decision => new { decision.SentinelId, decision.DecidedAt });
            entity.HasIndex(decision => new { decision.SentinelId, decision.DecidedAt }, "IX_sentinel_decisions_pending_digest")
                .HasFilter("\"PendingSummary\" IS NOT NULL");
            entity.HasIndex(decision => new { decision.SentinelId, decision.RecheckAt });
            entity.HasIndex(decision => new { decision.SentinelId, decision.SourceKind, decision.ThreadKey, decision.DecidedAt });
            entity.HasIndex(decision => new { decision.SentinelId, decision.SourceKind, decision.ObservationId }).IsUnique();
            entity.HasIndex(decision => new { decision.SourceKind, decision.ThreadKey })
                .HasFilter("\"Outcome\" = 'notified'");
            entity.HasOne<Sentinel>().WithMany()
                .HasForeignKey(decision => decision.SentinelId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ChatMessage>().WithMany()
                .HasForeignKey(decision => decision.MessageId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        model.Entity<SentinelNoticeLesson>(entity =>
        {
            entity.ToTable("notice_lessons");
            entity.HasKey(lesson => lesson.Id);
            entity.Property(lesson => lesson.Text).IsRequired().HasMaxLength(500);
            entity.Property(lesson => lesson.SourceKind).HasMaxLength(64);
        });
    }
}
