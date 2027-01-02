// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Sentinels;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Chat;
using Aegis.Infrastructure.Persistence;
using Aegis.Infrastructure.Proactivity;
using Microsoft.EntityFrameworkCore;

namespace Aegis.Infrastructure.Sentinels;

public sealed class SentinelService(AegisDbContext db, ReminderInterventionStore transactions,
    IEnumerable<ISentinelSource> sources, TimeProvider clock) : ISentinelService, ISentinelScheduler
{
    internal const string GeneralConversationTitle = "Acompanhamento geral do Gmail";
    // A previous worker only claims "active" rows and cannot enforce the new modes.
    internal const string GeneralActiveStatus = "general_active";
    internal const string TimedActiveStatus = "timed_active";
    internal const string NewsActiveStatus = "technology_news_active";
    internal const int DefaultNewsIntervalMinutes = 360;
    internal const int DefaultWeatherIntervalMinutes = 180;
    internal const int DefaultCalendarIntervalMinutes = 15;
    private const string NewsObjective = "Notícias de tecnologia";
    // The legacy IsGeneral singleton is reserved for Gmail. News has a stable
    // identity of its own and can be recreated or resumed without losing history.
    private static readonly Guid NewsSentinelId = new("ed381374-b576-4ce3-81b4-75da03dadd25");
    private static readonly string[] Gmail = ["gmail"];
    private static readonly string[] News = [TechnologyNewsSource.SourceKind];
    private readonly Dictionary<string, ISentinelSource> connectors = sources.ToDictionary(s => s.Kind, StringComparer.Ordinal);

    public async Task<SentinelView> CreateAsync(Guid conversationId, string objective, IReadOnlyList<string> sources,
        int? intervalMinutes, CancellationToken ct, DateTimeOffset? endsAt = null, int? maxNoticesPerDay = null)
    {
        var kinds = ValidateSources(sources);
        if (kinds.Contains(TechnologyNewsSource.SourceKind))
            throw NewsScope();
        var initiative = kinds.Contains(InitiativeSource.SourceKind);
        // The initiative has a fixed objective, looks at drawn times of the day and exists once.
        objective = initiative ? InitiativeSource.Objective : ValidateObjective(objective);
        if (initiative) RequireDaily(intervalMinutes);
        var task = kinds.Contains(SentinelTasks.SourceKind);
        var interval = ValidateInterval(intervalMinutes ?? (task || initiative ? SentinelTasks.DefaultIntervalMinutes
            : kinds.Contains(WeatherAlertSource.SourceKind) ? DefaultWeatherIntervalMinutes
            : kinds.Contains(CalendarChangeSource.SourceKind) ? DefaultCalendarIntervalMinutes : 5), task);
        ValidateNoticeLimit(maxNoticesPerDay, task);
        endsAt = ValidateEnd(endsAt, clock.GetUtcNow());
        var baselines = await GetBaselinesAsync(kinds, ct);
        return await transactions.Locked(async () =>
        {
            if (!await db.Conversations.AnyAsync(c => c.Id == conversationId && c.DeletedAt == null, ct))
                throw new SentinelException("sentinel_conversation_missing", "Abra uma conversa para criar o Sentinel.");
            if (initiative && await db.SentinelSourceStates.AnyAsync(s => s.Kind == InitiativeSource.SourceKind &&
                    db.Sentinels.Any(x => x.Id == s.SentinelId && x.Status != "deleted"), ct))
                throw new SentinelException("sentinel_initiative_exists", "A iniciativa já existe. Retome ou pause a que há.");
            var now = clock.GetUtcNow();
            var sentinel = new Sentinel
            {
                Id = Guid.NewGuid(), ConversationId = conversationId, Objective = objective, IntervalMinutes = interval,
                Status = endsAt is null ? "active" : TimedActiveStatus,
                EndsAt = ValidateEnd(endsAt, now), CreatedAt = now, UpdatedAt = now, NextRunAt = now,
                MaxNoticesPerDay = maxNoticesPerDay,
            };
            db.Sentinels.Add(sentinel);
            foreach (var kind in kinds)
                db.SentinelSourceStates.Add(new() { SentinelId = sentinel.Id, Kind = kind, Cursor = baselines[kind], LastSyncedAt = now });
            return View(sentinel, kinds, now);
        }, ct);
    }

    public async Task<SentinelView> EnableGeneralGmailAsync(CancellationToken ct)
    {
        var current = await db.Sentinels.AsNoTracking().SingleOrDefaultAsync(s => s.IsGeneral, ct);
        if (current is { Status: GeneralActiveStatus }) return View(current, Gmail, clock.GetUtcNow());

        var kinds = ValidateSources(Gmail);
        var baseline = (await GetBaselinesAsync(kinds, ct))["gmail"];
        return await transactions.Locked(async () =>
        {
            var now = clock.GetUtcNow();
            var sentinel = await db.Sentinels.SingleOrDefaultAsync(s => s.IsGeneral, ct);
            if (sentinel is { Status: GeneralActiveStatus }) return View(sentinel, Gmail, now);
            if (sentinel is null)
            {
                var conversation = await PrimaryConversationService.GetOrCreateLockedAsync(db, ct);
                sentinel = new Sentinel
                {
                    Id = Guid.NewGuid(), ConversationId = conversation.Id, Objective = GeneralConversationTitle,
                    IsGeneral = true, IntervalMinutes = 5, CreatedAt = now,
                };
                db.Sentinels.Add(sentinel);
                db.SentinelSourceStates.Add(new()
                    { SentinelId = sentinel.Id, Kind = "gmail", Cursor = baseline, LastSyncedAt = now });
            }
            else
            {
                var source = await db.SentinelSourceStates.SingleAsync(s => s.SentinelId == sentinel.Id && s.Kind == "gmail", ct);
                source.Cursor = baseline;
                source.LastSyncedAt = now;
                await CancelRechecksAsync(db, sentinel.Id, "sentinel_resumed", ct);
                await CancelPendingDigestAsync(db, sentinel.Id, "sentinel_resumed", ct);
            }
            sentinel.Status = GeneralActiveStatus;
            sentinel.LastError = null;
            ResetLease(sentinel, now);
            return View(sentinel, Gmail, now);
        }, ct);
    }

    public async Task<SentinelView> EnableTechnologyNewsAsync(string? interests, CancellationToken ct)
    {
        var kinds = ValidateSources(News);
        var objective = interests is null ? null : ValidateObjective(interests);
        return await transactions.Locked(async () =>
        {
            var now = clock.GetUtcNow();
            var sentinel = await db.Sentinels.SingleOrDefaultAsync(s => s.Id == NewsSentinelId, ct);
            if (sentinel is { Status: NewsActiveStatus } && (objective is null || sentinel.Objective == objective))
                return View(sentinel, kinds, now);

            var conversation = await PrimaryConversationService.GetOrCreateLockedAsync(db, ct);
            if (sentinel is null)
            {
                sentinel = new Sentinel
                {
                    Id = NewsSentinelId, CreatedAt = now, Objective = NewsObjective,
                    IntervalMinutes = DefaultNewsIntervalMinutes
                };
                db.Sentinels.Add(sentinel);
                db.SentinelSourceStates.Add(new()
                    { SentinelId = sentinel.Id, Kind = TechnologyNewsSource.SourceKind });
            }
            var wasActive = sentinel.Status == NewsActiveStatus;
            if (objective is not null) sentinel.Objective = objective;
            sentinel.ConversationId = conversation.Id;
            sentinel.Status = NewsActiveStatus;
            sentinel.LastError = null;
            ResetLease(sentinel, now);
            if (wasActive && await db.SentinelSourceStates.SingleOrDefaultAsync(
                s => s.SentinelId == sentinel.Id && s.Kind == TechnologyNewsSource.SourceKind, ct) is { } source)
                source.Cursor = null;
            return View(sentinel, kinds, now);
        }, ct);
    }

    public async Task<IReadOnlyList<SentinelView>> ListAsync(CancellationToken ct)
    {
        var watchers = await db.Sentinels.AsNoTracking().Where(s => s.Status != "deleted")
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).ToListAsync(ct);
        var ids = watchers.Select(s => s.Id).ToArray();
        var sourceRows = await db.SentinelSourceStates.AsNoTracking().Where(s => ids.Contains(s.SentinelId))
            .OrderBy(s => s.Kind).ToListAsync(ct);
        var bySentinel = sourceRows.ToLookup(s => s.SentinelId, s => s.Kind);
        var rounds = await db.SentinelDecisions.AsNoTracking().Where(d => ids.Contains(d.SentinelId) &&
                d.ThreadKey == TechnologyNewsSource.RoundThread)
            .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id)
            .Select(d => new { d.SentinelId, d.Outcome, d.Reason, d.DecidedAt }).ToListAsync(ct);
        var latestRounds = rounds.GroupBy(d => d.SentinelId).ToDictionary(g => g.Key, g => g.First());
        var now = clock.GetUtcNow();
        return watchers.Select(s => View(s, bySentinel[s.Id].ToArray(), now,
            latestRounds.TryGetValue(s.Id, out var round) ? new SentinelRoundView(round.Outcome, round.Reason, round.DecidedAt) : null)).ToArray();
    }

    public async Task<SentinelView> UpdateAsync(Guid id, string? objective, IReadOnlyList<string>? sources,
        int? intervalMinutes, string? state, CancellationToken ct, DateTimeOffset? endsAt = null,
        int? maxNoticesPerDay = null, bool clearNoticeLimit = false)
    {
        objective = objective is null ? null : ValidateObjective(objective);
        // Checked against the final sources below: only scheduled tasks accept more than a day.
        var interval = intervalMinutes is { } intervalValue ? ValidateInterval(intervalValue, task: true) : (int?)null;
        if (state is not (null or "active" or "paused" or "deleted"))
            throw new SentinelException("sentinel_invalid_state", "Use ativo, pausado ou excluído.");
        var startedAt = clock.GetUtcNow();
        endsAt = ValidateEnd(endsAt, startedAt);
        if (clearNoticeLimit && maxNoticesPerDay is not null)
            throw new SentinelException("sentinel_invalid_notice_limit", "Informe um limite ou pedido para remover o limite, não os dois.");
        if (objective is null && sources is null && interval is null && state is null && endsAt is null &&
            maxNoticesPerDay is null && !clearNoticeLimit)
            throw new SentinelException("sentinel_no_change", "Informe o que precisa mudar.");

        var current = await db.Sentinels.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        RequireExisting(current);
        var isNews = id == NewsSentinelId;
        if (isNews && (objective is not null || sources is not null || interval is not null || endsAt is not null))
            throw NewsScope();
        if (current!.IsGeneral && (objective is not null || sources is not null || endsAt is not null))
            throw new SentinelException("sentinel_general_scope", "O acompanhamento geral permanece vinculado ao Gmail. Use um Sentinel específico para mudar o objetivo ou definir um prazo.");
        var prior = await db.SentinelSourceStates.AsNoTracking().Where(s => s.SentinelId == id)
            .OrderBy(s => s.Kind).Select(s => s.Kind).ToArrayAsync(ct);
        var kinds = sources is null ? prior : ValidateSources(sources);
        if (!isNews && kinds.Contains(TechnologyNewsSource.SourceKind))
            throw NewsScope();
        if (kinds.Contains(InitiativeSource.SourceKind))
        {
            if (!prior.Contains(InitiativeSource.SourceKind) || objective is not null || sources is not null)
                throw new SentinelException("sentinel_initiative_scope", "A iniciativa tem objetivo e fonte fixos. Só dá para pausar, retomar ou excluir.");
            RequireDaily(interval);
        }
        var task = kinds.Contains(SentinelTasks.SourceKind);
        if (!task && (interval ?? current!.IntervalMinutes) > 1440)
            throw new SentinelException("sentinel_invalid_interval", "Use um intervalo entre 1 minuto e 24 horas.");
        ValidateNoticeLimit(maxNoticesPerDay, task);
        var finalEnd = endsAt ?? current.EndsAt;
        if (state == "active" && finalEnd <= startedAt)
            throw new SentinelException("sentinel_expired", "Defina um novo horário de encerramento para reativar esse Sentinel.");
        var willRun = state is null ? IsRunning(current) : state == "active";
        var resume = willRun && (finalEnd is null || finalEnd > startedAt) &&
            (current.Status == "paused" || current.EndsAt <= startedAt);
        // The initiative ledger lives in its cursor: resuming must not reset it.
        var newBaselines = state == "deleted" ? [] : resume ? kinds.Where(kind => kind != InitiativeSource.SourceKind).ToArray() : kinds.Except(prior, StringComparer.Ordinal).ToArray();
        var baselines = await GetBaselinesAsync(newBaselines, ct);

        return await transactions.Locked(async () =>
        {
            var sentinel = await db.Sentinels.SingleOrDefaultAsync(s => s.Id == id, ct);
            RequireExisting(sentinel);
            if (sentinel!.Revision != current.Revision)
                throw new SentinelException("sentinel_changed", "O Sentinel mudou. Consulte a lista e tente novamente.");

            var now = clock.GetUtcNow();
            var existing = await db.SentinelSourceStates.Where(s => s.SentinelId == id).ToListAsync(ct);
            foreach (var row in existing.Where(row => !kinds.Contains(row.Kind)))
                db.SentinelSourceStates.Remove(row);
            foreach (var (kind, cursor) in baselines)
            {
                var row = existing.SingleOrDefault(s => s.Kind == kind);
                if (row is null)
                    db.SentinelSourceStates.Add(new() { SentinelId = id, Kind = kind, Cursor = cursor, LastSyncedAt = now });
                else { row.Cursor = cursor; row.LastSyncedAt = now; }
            }
            if (objective is not null) sentinel.Objective = objective;
            if (interval is { } value) sentinel.IntervalMinutes = value;
            if (endsAt is not null) sentinel.EndsAt = ValidateEnd(endsAt, now);
            if (clearNoticeLimit || !task) sentinel.MaxNoticesPerDay = null;
            if (maxNoticesPerDay is { } limit) sentinel.MaxNoticesPerDay = limit;
            if (willRun)
                sentinel.Status = isNews ? NewsActiveStatus : sentinel.IsGeneral ? GeneralActiveStatus :
                    sentinel.EndsAt is null ? "active" : TimedActiveStatus;
            else if (state is not null)
                sentinel.Status = state;
            ResetLease(sentinel, now);
            if (resume || kinds.Except(prior).Any()) sentinel.LastError = null;

            if (objective is not null || sources is not null || state == "deleted" || resume)
                await CancelRechecksAsync(db, id, "sentinel_updated", ct);
            if (sentinel.IsGeneral && (state is "paused" or "deleted" || resume))
                await CancelPendingDigestAsync(db, id, "sentinel_updated", ct);
            return View(sentinel, kinds, now);
        }, ct);
    }

    public async Task<InitiativeStatus?> InitiativeStatusAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Sentinels.AnyAsync(s => s.Id == id && s.Status != "deleted", ct)) throw NotFound();
        var cursor = await db.SentinelSourceStates.AsNoTracking().Where(s => s.SentinelId == id && s.Kind == InitiativeSource.SourceKind)
            .Select(s => s.Cursor).SingleOrDefaultAsync(ct);
        if (cursor is null) return null;
        var row = await db.Sentinels.AsNoTracking().Where(s => s.Id == id).SingleAsync(ct);
        var now = clock.GetUtcNow();
        return InitiativeSource.ReadStatus(cursor, row.NextRunAt, now, ViewState(row, now) == "active");
    }

    public async Task<IReadOnlyList<SentinelHistoryItem>> HistoryAsync(Guid id, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100) throw new SentinelException("sentinel_invalid_limit", "Use entre 1 e 100 registros.");
        if (!await db.Sentinels.AnyAsync(s => s.Id == id && s.Status != "deleted", ct)) throw NotFound();
        var decisions = await db.SentinelDecisions.AsNoTracking().Where(s => s.SentinelId == id && s.Outcome != "joined")
            .OrderByDescending(s => s.DecidedAt).ThenByDescending(s => s.Id).Take(limit).ToListAsync(ct);
        return decisions.Select(Item).ToArray();
    }

    public Task<SentinelHistoryItem> AcknowledgeAsync(Guid id, Guid decisionId, CancellationToken ct) =>
        transactions.Locked(async () =>
        {
            if (!await db.Sentinels.AnyAsync(s => s.Id == id && s.Status != "deleted", ct)) throw NotFound();
            var decision = await db.SentinelDecisions.SingleOrDefaultAsync(s => s.SentinelId == id && s.Id == decisionId, ct);
            if (decision?.MessageId is null)
                throw new SentinelException("sentinel_notice_missing", "Escolha um aviso que consta no histórico.");
            decision.AcknowledgedAt ??= clock.GetUtcNow();
            return Item(decision);
        }, ct);

    public Task RequestRunAsync(Guid sentinelId, string source, DateTimeOffset when, CancellationToken ct) =>
        transactions.Locked(async () =>
        {
            var sentinel = await db.Sentinels.SingleOrDefaultAsync(s => s.Id == sentinelId &&
                (s.Status == "active" || s.Status == GeneralActiveStatus || s.Status == TimedActiveStatus || s.Status == NewsActiveStatus), ct);
            if (sentinel is null || sentinel.EndsAt <= clock.GetUtcNow() ||
                !await db.SentinelSourceStates.AnyAsync(s => s.SentinelId == sentinelId && s.Kind == source, ct))
                return false;
            var target = when.ToUniversalTime();
            if (target < sentinel.NextRunAt) sentinel.NextRunAt = target;
            return true;
        }, ct);

    internal static async Task ResetGeneralGmailSourceAsync(AegisDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var sentinel = await db.Sentinels.SingleOrDefaultAsync(s => s.IsGeneral && s.Status == GeneralActiveStatus, ct);
        if (sentinel is null) return;
        var source = await db.SentinelSourceStates.SingleAsync(s => s.SentinelId == sentinel.Id && s.Kind == "gmail", ct);
        source.Cursor = null;
        source.LastSyncedAt = null;
        ResetLease(sentinel, now);
        await CancelRechecksAsync(db, sentinel.Id, "gmail_connection_changed", ct);
        await CancelPendingDigestAsync(db, sentinel.Id, "gmail_connection_changed", ct);
    }

    private static void ResetLease(Sentinel sentinel, DateTimeOffset now)
    {
        sentinel.Revision++;
        sentinel.UpdatedAt = now;
        sentinel.NextRunAt = now;
        sentinel.LeaseToken = null;
        sentinel.LeaseUntil = null;
    }

    private static async Task CancelRechecksAsync(AegisDbContext db, Guid id, string reason, CancellationToken ct)
    {
        var pending = await db.SentinelDecisions.Where(s => s.SentinelId == id && s.RecheckAt != null).ToListAsync(ct);
        foreach (var decision in pending)
        {
            decision.RecheckAt = null;
            decision.RecheckEvidence = null;
            decision.Outcome = "superseded";
            decision.Reason = reason;
        }
    }

    private static async Task CancelPendingDigestAsync(AegisDbContext db, Guid id, string reason, CancellationToken ct)
    {
        var pending = await db.SentinelDecisions.Where(d => d.SentinelId == id && d.PendingSummary != null).ToListAsync(ct);
        foreach (var decision in pending)
        {
            decision.PendingSummary = null;
            decision.Outcome = "superseded";
            decision.Reason = reason;
        }
    }

    private async Task<Dictionary<string, string>> GetBaselinesAsync(IEnumerable<string> kinds, CancellationToken ct)
    {
        var baselines = new Dictionary<string, string>(StringComparer.Ordinal);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        foreach (var kind in kinds)
        {
            try { baselines[kind] = (await connectors[kind].ReadAsync(null, null, timeout.Token)).Cursor; }
            catch (SentinelSourceException error)
            { throw new SentinelException(error.Code, SourceProblem(kind, error.Code, error.Authentication)); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new SentinelException("sentinel_source_timeout", SourceProblem(kind, "timeout")); }
        }
        return baselines;
    }

    internal static string SourceProblem(string kind, string code, SentinelSourceAuthentication? authentication = null)
    {
        if (authentication is not null)
            return $"O Sentinel perdeu o acesso à fonte {authentication.SourceName}. Reconecte a conta para retomar o acompanhamento.";

        if (code == "github_not_configured")
            return "Para avisos do GitHub, crie um token clássico com o escopo notifications (repo só para repositórios privados), guarde-o como AEGIS_GITHUB_TOKEN no .env do servidor e reinicie a API.";
        return code == "gmail_api_disabled"
            ? "O Gmail está indisponível para este Sentinel. Confira o acesso à API do Gmail."
            : $"O Sentinel está temporariamente sem acesso a {(kind == "gmail" ? "Gmail" : "uma das fontes")}.";
    }

    private string[] ValidateSources(IReadOnlyList<string> sources)
    {
        var values = sources.Select(s => (s ?? "").Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal).Order().ToArray();
        if (values.Length == 0 || values.Any(s => !connectors.ContainsKey(s)))
            throw new SentinelException("sentinel_invalid_source", "Escolha uma fonte disponível, como Gmail.");
        // A task's 31-day interval must not relax the 24-hour rule of the other sources.
        if ((values.Contains(SentinelTasks.SourceKind) || values.Contains(InitiativeSource.SourceKind)) && values.Length > 1)
            throw new SentinelException("sentinel_invalid_source", "Tarefa programada não pode ser combinada com outras fontes. Crie um Sentinel separado.");
        return values;
    }

    // The initiative's interval is the longest gap between its routine looks: from 4 to 24 hours.
    private static void RequireDaily(int? interval)
    {
        if (interval is not null && interval is < 240 or > 1440)
            throw new SentinelException("sentinel_invalid_interval", "A iniciativa olha ao longo do dia: use um intervalo de 4 a 24 horas.");
    }

    private static string ValidateObjective(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 1200 ? value.Trim() :
            throw new SentinelException("sentinel_invalid_objective", "Descreva o objetivo em até 1200 caracteres.");

    // Other sources keep the 24-hour rule; scheduled tasks accept up to 31 days.
    private static int ValidateInterval(int value, bool task = false) =>
        value is >= 1 and <= 1440 || task && value is >= 1 and <= SentinelTasks.MaximumIntervalMinutes ? value :
            throw new SentinelException("sentinel_invalid_interval", task
                ? "Use um intervalo entre 1 minuto e 31 dias."
                : "Use um intervalo entre 1 minuto e 24 horas.");

    private static void ValidateNoticeLimit(int? limit, bool task)
    {
        if (limit is null) return;
        if (!task)
            throw new SentinelException("sentinel_invalid_notice_limit", "O limite diário de avisos vale só para tarefas programadas.");
        if (limit is < 1 or > SentinelTasks.MaximumNoticesPerDay)
            throw new SentinelException("sentinel_invalid_notice_limit", $"Use de 1 a {SentinelTasks.MaximumNoticesPerDay} avisos por dia, ou remova o limite.");
    }

    private static DateTimeOffset? ValidateEnd(DateTimeOffset? value, DateTimeOffset now) =>
        value <= now ? throw new SentinelException("sentinel_invalid_end", "Escolha um horário de encerramento futuro.") : value?.ToUniversalTime();

    private static void RequireExisting(Sentinel? value)
    {
        if (value is null || value.Status == "deleted") throw NotFound();
    }

    private static SentinelException NotFound() => new("sentinel_not_found", "Consulte a lista de Sentinels para localizar esse observador.");
    private static SentinelException NewsScope() => new("sentinel_news_scope", "Use o acompanhamento geral de notícias. Você pode ativar, pausar e indicar interesses. A Aegis escolhe a cadência e as fontes.");
    internal static bool IsRunning(Sentinel sentinel) => sentinel.Status is "active" or GeneralActiveStatus or TimedActiveStatus or NewsActiveStatus;
    private static string ViewState(Sentinel sentinel, DateTimeOffset now) =>
        IsRunning(sentinel) ? (sentinel.EndsAt <= now ? "expired" : "active") : sentinel.Status;
    private static SentinelView View(Sentinel s, IReadOnlyList<string> kinds, DateTimeOffset now, SentinelRoundView? lastRound = null)
    {
        var state = ViewState(s, now);
        return new(s.Id, s.Objective, kinds, s.IntervalMinutes, state, state == "active" ? s.NextRunAt : null, s.LastError,
            s.IsGeneral || s.Id == NewsSentinelId, s.EndsAt, lastRound, s.MaxNoticesPerDay);
    }
    private static SentinelHistoryItem Item(SentinelDecision s) =>
        new(s.Id, s.SourceKind, s.ObservedAt, s.DecidedAt, s.Outcome, s.Reason, s.IsRead, s.Completion,
            s.AcknowledgedAt, s.ReferenceUrl, s.RecheckAt, s.MessageId);
}
