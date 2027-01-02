// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using System.Text.Encodings.Web;
using System.Linq.Expressions;
using System.Text;

namespace Aegis.Domain.Entities;

public enum ReminderStatus { Scheduled, Processing, Triggered, Cancelled, Failed, Paused }

public sealed class Reminder : AuditableEntity
{
    private Reminder() { }
    public Reminder(string text, DateTimeOffset dueAt, string timeZoneId, Guid? sourceConversationId, DateTimeOffset now)
    {
        ValidateText(text);
        if (dueAt <= now) throw new ArgumentException("O horário do lembrete precisa estar no futuro.");
        InitializeAudit(now);
        Text = text.Trim();
        DueAtUtc = dueAt.ToUniversalTime();
        TimeZoneId = timeZoneId;
        SourceConversationId = sourceConversationId;
        NextAttemptAt = DueAtUtc;
        DeliveryUntil = DueAtUtc.AddMinutes(10);
    }
    public Guid? SeriesId { get; private set; }
    public string? OccurrenceKey { get; private set; }
    public int Revision { get; private set; } = 1;
    public int Generation { get; private set; } = 1;
    public bool IsException { get; private set; }
    public string DeliveryPolicy { get; private set; } = "allEligible";
    public DateTimeOffset? DeliveryUntil { get; private set; }
    public Guid? SourceEventId { get; private set; }
    public Guid? ObserverNodeId { get; private set; }
    public DateTimeOffset? ObserverPostedAt { get; private set; }
    public string Text { get; private set; } = "";
    public DateTimeOffset DueAtUtc { get; private set; }
    public string TimeZoneId { get; private set; } = "";
    public ReminderStatus Status { get; private set; }
    public Guid? SourceConversationId { get; private set; }
    public DateTimeOffset? TriggeredAt { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }
    public DateTimeOffset? OpenedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset? ProcessingStartedAt { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }
    public Guid? LeaseId { get; private set; }
    // v0.11.0: the row is the task; the reminder is when (or where) it calls. Columns after SeenAt are filled by later deliveries.
    public DateTimeOffset? SeenAt { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }
    public DateTimeOffset? ExpiredAt { get; private set; }
    public bool Urgent { get; private set; }
    public string? ItemsJson { get; private set; }
    public int Returns { get; private set; }
    public DateTimeOffset? ReturnAt { get; private set; }
    public Guid? WaitRuleId { get; private set; }
    public string? WaitLabel { get; private set; }
    public DateTimeOffset? WakeAt { get; private set; }
    public int WakeChecks { get; private set; }

    // A task without a time (or waiting for a place) keeps this date so an old server still reads the row and never claims it.
    public static readonly DateTimeOffset NoDue = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);
    // The one definition of "open": not done, not closed by the system, not cancelled, and not a plain acknowledgement from before v0.11.0.
    public static readonly Expression<Func<Reminder, bool>> OpenExpression = r => r.DoneAt == null && r.ExpiredAt == null &&
        r.Status != ReminderStatus.Cancelled && (r.AcknowledgedAt == null || r.SeenAt != null);
    private static readonly Func<Reminder, bool> OpenFunc = OpenExpression.Compile();
    public bool IsOpen => OpenFunc(this);
    // When tasks began. A row that fired (or failed) before this and was never answered is old history, not "open": it shows in the history and can still be marked done.
    public static readonly DateTimeOffset TasksBegan = new(2027, 1, 2, 3, 0, 0, TimeSpan.Zero);
    public static readonly Expression<Func<Reminder, bool>> BacklogExpression = r => (r.Status == ReminderStatus.Triggered || r.Status == ReminderStatus.Failed) &&
        r.AcknowledgedAt == null && r.DueAtUtc < TasksBegan;
    private static readonly Func<Reminder, bool> BacklogFunc = BacklogExpression.Compile();
    public bool IsBacklog => BacklogFunc(this);
    // "Open" for every list and context: what still has to be done, without the backlog. Actions keep using OpenExpression, so a backlog row can still be marked done.
    public static readonly Expression<Func<Reminder, bool>> ListedOpenExpression = Expression.Lambda<Func<Reminder, bool>>(
        Expression.AndAlso(OpenExpression.Body, Expression.Not(new Swap(BacklogExpression.Parameters[0], OpenExpression.Parameters[0]).Visit(BacklogExpression.Body)!)), OpenExpression.Parameters[0]);
    // Lets a query written as (row, open) => ... use the one rule above without repeating it.
    public static Expression<Func<Reminder, T>> WithListedOpen<T>(Expression<Func<Reminder, bool, T>> query) => Expression.Lambda<Func<Reminder, T>>(
        new Swap(query.Parameters[1], new Swap(ListedOpenExpression.Parameters[0], query.Parameters[0]).Visit(ListedOpenExpression.Body)!).Visit(query.Body)!, query.Parameters[0]);
    private sealed class Swap(Expression from, Expression to) : ExpressionVisitor { public override Expression? Visit(Expression? node) => node == from ? to : base.Visit(node); }
    public string Phase => DoneAt is not null ? "done" : ExpiredAt is not null ? "expired" : Status == ReminderStatus.Cancelled ? "cancelled" : IsBacklog ? "acknowledged" :
        AcknowledgedAt is not null ? (SeenAt is not null ? "seen" : "acknowledged") : Status == ReminderStatus.Paused ? "paused" :
        Status == ReminderStatus.Failed ? "failed" : WaitRuleId is not null ? "waiting" : DueAtUtc == NoDue ? "untimed" :
        TriggeredAt is not null ? "rang" : "scheduled";
    public static Reminder Untimed(string text, string timeZoneId, Guid? sourceConversationId, DateTimeOffset now)
    {
        ValidateText(text);
        var reminder = new Reminder();
        reminder.InitializeAudit(now);
        reminder.Text = text.Trim(); reminder.TimeZoneId = timeZoneId; reminder.SourceConversationId = sourceConversationId;
        reminder.DueAtUtc = reminder.NextAttemptAt = NoDue;
        return reminder;
    }

    // A task that waits for a place: it never rings until the rule's arrival (or exit) plus its delay, and the server then checks the phone is still there.
    public static Reminder Waiting(string text, string timeZoneId, Guid? sourceConversationId, Guid ruleId, string label, bool urgent, IEnumerable<string>? items, DateTimeOffset now)
    {
        var reminder = Untimed(text, timeZoneId, sourceConversationId, now);
        reminder.WaitRuleId = ruleId; reminder.WaitLabel = label; reminder.Urgent = urgent;
        if (items is not null) reminder.SetItems(items);
        return reminder;
    }
    // "Quando eu chegar em...": the open task goes back to waiting, with a new Generation so the old copy is withdrawn.
    public void WaitForPlace(Guid ruleId, string label, DateTimeOffset now)
    {
        if (!IsOpen) throw new ArgumentException("Esta ocorrência não pode ser adiada.");
        DueAtUtc = NextAttemptAt = NoDue; DeliveryUntil = null;
        Generation++; Revision++; Status = ReminderStatus.Scheduled; TriggeredAt = null; AcknowledgedAt = null; SeenAt = null; OpenedAt = null;
        Returns = 0; ClearWaiting(); WaitRuleId = ruleId; WaitLabel = label;
        LeaseId = null; LeaseExpiresAt = null; ProcessingStartedAt = null; ObserverPostedAt = null; Touch(now);
    }
    // Every arrival restarts the count: the last one wins.
    public void Arm(DateTimeOffset wakeAt, DateTimeOffset now)
    {
        if (WaitRuleId is null || !IsOpen) return;
        WakeAt = wakeAt.ToUniversalTime(); WakeChecks = 0; Revision++; Touch(now);
    }
    // The position said he is not there (or nothing can be said yet): stop counting and wait for the next arrival.
    public void Disarm(DateTimeOffset now) { if (WakeAt is null) return; WakeAt = null; WakeChecks = 0; Revision++; Touch(now); }
    // No recent position: ask again in a minute, at most 30 times.
    public void CheckLater(DateTimeOffset now)
    {
        WakeChecks++;
        if (WakeChecks >= MaxWakeChecks) { WakeAt = null; WakeChecks = 0; Revision++; } else WakeAt = now.AddMinutes(1);
        Touch(now);
    }
    public const int MaxWakeChecks = 30;
    // Its rule ended (cancelled or done): the task stays open, without a place to wait for.
    public void StopWaiting(DateTimeOffset now) { if (WaitRuleId is null) return; ClearWaiting(); Revision++; Touch(now); }
    // The wait is over: the ordinary delivery takes the row, with the whole speech window.
    public void Ring(DateTimeOffset now)
    {
        if (WaitRuleId is null || !IsOpen) return;
        WaitRuleId = null; WaitLabel = null; WakeAt = null; WakeChecks = 0;
        DueAtUtc = NextAttemptAt = now; DeliveryUntil = now.AddMinutes(10); Revision++; Touch(now);
    }

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public IReadOnlyList<ReminderItem> Items => ReminderItems.Parse(ItemsJson);
    // Done closes the whole list without rewriting it, so Desfazer brings the marks back as they were.
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public IReadOnlyList<ReminderItem> ItemsShown => DoneAt is null ? Items : [.. Items.Select(i => i with { Done = true })];
    // What the notification says and what is spoken: the title and what is still missing.
    public string Announcement() => ReminderItems.Announcement(Text, Items);
    // The shopping list is the one open task without a time called "Lista de compras": up to 60 items, it never rings, so its announcement has no length limit, and ticking the last item does not close it.
    public const string ShoppingTitle = "Lista de compras";
    public bool IsShopping => Text == ShoppingTitle && SeriesId is null && DueAtUtc == NoDue && DoneAt is null;
    public static readonly Expression<Func<Reminder, bool>> ShoppingExpression = r => r.Text == ShoppingTitle && r.SeriesId == null && r.DueAtUtc == NoDue;
    public static readonly Expression<Func<Reminder, bool>> NotShoppingExpression = Expression.Lambda<Func<Reminder, bool>>(Expression.Not(ShoppingExpression.Body), ShoppingExpression.Parameters);
    private void ReplaceItems(IEnumerable<string> texts, string title)
    {
        var shopping = IsShopping && title == ShoppingTitle;
        var items = ReminderItems.Replace(Items, texts, shopping ? ReminderItems.MaxShoppingItems : ReminderItems.MaxItems);
        if (!shopping) ValidateText(ReminderItems.Announcement(title, [.. items.Select(i => i with { Done = false })])); // the longest form, so an untick can never fail
        ItemsJson = ReminderItems.Serialize(items);
    }
    public void SetItems(IEnumerable<string> texts) => ReplaceItems(texts, Text);
    // Shopping list edits by item text, so a tick queued offline on the phone never hits the wrong line. Ticked items go to the end.
    // The screen always sends the whole text, so it asks for exact matching; the chat tool may give part of a name.
    public ShoppingOutcome ApplyShopping(string action, IReadOnlyList<string> texts, DateTimeOffset now, bool exact = false)
    {
        if (!IsShopping) throw new ArgumentException("Esta tarefa não é a lista de compras.");
        RequireOpen();
        var items = Items.ToList();
        var o = new ShoppingOutcome();
        var asked = ReminderItems.Validate(texts.Select(ReminderItems.Clean), ReminderItems.MaxShoppingItems);
        if (action is not ("add" or "remove" or "tick" or "untick" or "show" or "clear_done")) throw new ArgumentException("Ação da lista inválida.");
        if (action is not ("show" or "clear_done") && asked.Count == 0) throw new ArgumentException("Informe os itens.");
        foreach (var t in asked)
        {
            var at = ReminderItems.Find(items, t, exactOnly: exact || action == "add");
            switch (action)
            {
                case "add" when at < 0:
                    if (items.Count >= ReminderItems.MaxShoppingItems) throw new ArgumentException("A lista aceita até 60 itens.");
                    items.Add(new(t, false)); o.Added.Add(t); break;
                case "add": if (items[at].Done) { items[at] = items[at] with { Done = false }; o.Unticked.Add(items[at].Text); } else o.Duplicates.Add(items[at].Text); break;
                case "remove": if (at < 0) o.Missing.Add(t); else { o.Removed.Add(items[at].Text); items.RemoveAt(at); } break;
                case "tick" or "untick":
                    if (at < 0) { o.Missing.Add(t); break; }
                    if (items[at].Done == (action == "tick")) break;
                    items[at] = items[at] with { Done = action == "tick" }; (action == "tick" ? o.Ticked : o.Unticked).Add(items[at].Text); break;
            }
        }
        if (action == "clear_done") { o.Cleared = items.RemoveAll(i => i.Done); }
        items = [.. items.Where(i => !i.Done), .. items.Where(i => i.Done)];
        var changed = o.Added.Count + o.Removed.Count + o.Ticked.Count + o.Unticked.Count + o.Cleared > 0;
        if (changed) { ItemsJson = ReminderItems.Serialize(items); Revision++; Touch(now); }
        o.Items = items;
        return o;
    }
    // Ticks (or unticks) items by number, from 1. The last tick closes the task.
    public void Tick(IReadOnlyCollection<int> numbers, bool done, DateTimeOffset now)
    {
        RequireOpen();
        var items = Items.ToList();
        if (items.Count == 0 || numbers.Count == 0 || numbers.Any(n => n < 1 || n > items.Count)) throw new ArgumentException("Item inexistente.");
        foreach (var n in numbers) items[n - 1] = items[n - 1] with { Done = done };
        if (!IsShopping) ValidateText(ReminderItems.Announcement(Text, items));
        ItemsJson = ReminderItems.Serialize(items);
        if (done && !IsShopping && items.All(i => i.Done)) { Done(now); return; }
        Revision++; Touch(now);
    }

    public void Update(string? text, DateTimeOffset? dueAt, DateTimeOffset now, string? timeZoneId = null, bool? urgent = null, IReadOnlyList<string>? items = null)
    {
        RequireOpen();
        if (text is null && dueAt is null && urgent is null && items is null) throw new ArgumentException("Informe texto, horário, urgência ou itens para alterar.");
        if (text is not null) ValidateText(text);
        if (dueAt is not null && dueAt <= now) throw new ArgumentException("O horário precisa estar no futuro.");
        if (text is not null || items is not null) ReplaceItems(items ?? Items.Select(i => i.Text), text?.Trim() ?? Text);
        // Text can change at any time; the notification buttons keep working because answers follow the cycle, not the revision.
        var reschedulable = Status is (ReminderStatus.Scheduled or ReminderStatus.Paused) && TriggeredAt is null && WaitRuleId is null;
        if (timeZoneId is not null) TimeZoneId = timeZoneId;
        if (text is not null) Text = text.Trim();
        if (urgent is not null) SetUrgent(urgent.Value, now, touch: false);
        if (dueAt is not null && !reschedulable) { SnoozeTo(now, dueAt.Value); return; }
        if (dueAt is not null) { NextAttemptAt = DueAtUtc = dueAt.Value.ToUniversalTime(); DeliveryUntil = DueAtUtc.AddMinutes(10); }
        IsException = SeriesId is not null; Revision++;
        Touch(now);
    }
    public void Cancel(DateTimeOffset now)
    {
        if (Status == ReminderStatus.Cancelled) return;
        RequireOpen();
        Status = ReminderStatus.Cancelled;
        CancelledAt = now;
        ClearWaiting();
        IsException = SeriesId is not null; Revision++;
        Touch(now);
    }
    private void RequireOpen() { if (!IsOpen) throw new ArgumentException("Esta tarefa já está fechada."); }
    private void ClearWaiting() { ReturnAt = null; WaitRuleId = null; WaitLabel = null; WakeAt = null; WakeChecks = 0; }
    public static void ValidateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > 600 ||
            Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(text.Trim(), new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) > 1900)
            throw new ArgumentException("O texto deve conter entre 1 e 600 caracteres.");
    }
    public bool CanClaim(DateTimeOffset now) => AcknowledgedAt is null && DueAtUtc <= now &&
        (Status == ReminderStatus.Scheduled && NextAttemptAt <= now ||
         Status == ReminderStatus.Processing && LeaseExpiresAt <= now);
    public void Claim(Guid leaseId, DateTimeOffset now)
    {
        if (!CanClaim(now)) throw new InvalidOperationException("Reminder cannot be claimed.");
        Status = ReminderStatus.Processing;
        LeaseId = leaseId;
        ProcessingStartedAt = now;
        LeaseExpiresAt = now.AddMinutes(2);
        Touch(now);
    }
    public bool OwnsLease(Guid leaseId) => Status == ReminderStatus.Processing && LeaseId == leaseId;
    public bool BeginTrigger(DateTimeOffset now)
    {
        if (TriggeredAt is not null) return false;
        TriggeredAt = now;
        Touch(now);
        return true;
    }
    public void RenewLease(DateTimeOffset now) { LeaseExpiresAt = now.AddMinutes(2); Touch(now); }
    public void Finish(DateTimeOffset? retryAt, bool anyAccepted, DateTimeOffset now)
    {
        Status = AcknowledgedAt is not null ? ReminderStatus.Triggered : retryAt is not null ? ReminderStatus.Scheduled : anyAccepted ? ReminderStatus.Triggered : ReminderStatus.Failed;
        if (retryAt is not null && AcknowledgedAt is null) NextAttemptAt = retryAt.Value;
        // Also after a failed delivery: a phone that was off must not make an urgent task give up.
        if (retryAt is null && AcknowledgedAt is null && DoneAt is null && ExpiredAt is null) ReturnAt = NextReturn(now);
        LeaseId = null;
        LeaseExpiresAt = null;
        Touch(now);
    }
    // Insistence: a task that got no answer comes back. Urgent: up to 12 times (5 min, then 15 min after the sixth); the rest: once, after 30 min, never in the quiet hours.
    public const int MaxUrgentReturns = 12, MaxPlainReturns = 1;
    public int MaxReturns => Urgent ? MaxUrgentReturns : MaxPlainReturns;
    public TimeSpan ReturnInterval => TimeSpan.FromMinutes(!Urgent ? 30 : Returns < 6 ? 5 : 15);
    // Unanswered after a ring, with returns left. Untimed and waiting rows never rang, so they never return.
    private bool CanReturn => TriggeredAt is not null && AcknowledgedAt is null && DoneAt is null && ExpiredAt is null && Status != ReminderStatus.Cancelled &&
        Status != ReminderStatus.Paused && WaitRuleId is null && DueAtUtc != NoDue && Returns < MaxReturns;
    private DateTimeOffset? NextReturn(DateTimeOffset now)
    {
        if (!CanReturn) return null;
        var at = DueAtUtc + ReturnInterval; if (at < now) at = now;
        return Urgent ? at : AfterQuietHours(at);
    }
    // 22:00 to 07:00 in the reminder's zone belongs to the plain returns' silence: they wait for 07:00.
    private DateTimeOffset AfterQuietHours(DateTimeOffset at)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        if (local.Hour is >= 7 and < 22) return at;
        var morning = local.Date.AddHours(7); if (local.Hour >= 22) morning = morning.AddDays(1);
        return ReminderCalendar.ResolveLocal(morning, zone);
    }
    public void SetUrgent(bool urgent, DateTimeOffset now, bool touch = true)
    {
        if (Urgent == urgent) return;
        Urgent = urgent;
        // Turning it on or off after the ring changes when (and whether) it comes back.
        if (ReturnAt is not null || Status is ReminderStatus.Triggered or ReminderStatus.Failed) ReturnAt = NextReturn(now);
        if (touch) { Revision++; Touch(now); }
    }
    // The server's own snooze: same mechanism, new Generation, so the old copy is withdrawn. Rechecked under the lock.
    public bool TryReturn(DateTimeOffset now)
    {
        if (ReturnAt is null || ReturnAt > now || Status == ReminderStatus.Processing) return false;
        if (!CanReturn) { ReturnAt = null; Touch(now); return false; }
        if (!Urgent && AfterQuietHours(now) > now) { ReturnAt = AfterQuietHours(now); Touch(now); return false; }
        DueAtUtc = NextAttemptAt = now; DeliveryUntil = now.AddMinutes(10);
        Generation++; Returns++; Revision++; Status = ReminderStatus.Scheduled; TriggeredAt = null; OpenedAt = null; ReturnAt = null;
        LeaseId = null; LeaseExpiresAt = null; ProcessingStartedAt = null; ObserverPostedAt = null; Touch(now);
        return true;
    }
    // A series row that rang expires when the next one rings: one notice per habit.
    public void Expire(DateTimeOffset now)
    {
        Status = ReminderStatus.Cancelled; CancelledAt = now; ExpiredAt = now; ClearWaiting(); Revision++; Touch(now);
    }
    // "Vi": silences the notice and keeps the task open. The pre-v0.11.0 OK lands here too.
    public void Acknowledge(DateTimeOffset now)
    {
        // Between a return and its new delivery the row has no TriggeredAt, but the answer still belongs to the cycle.
        if (TriggeredAt is null && Returns == 0) throw new ArgumentException("O lembrete ainda não disparou.");
        if (AcknowledgedAt is null)
        {
            AcknowledgedAt = SeenAt = now;
            ReturnAt = null;
            Revision++;
            Touch(now);
            // Global recognition fulfills notification work without cancelling the reminder.
            // Existing delivery attempts retain their original outcomes/retry audit.
        }
        if (Status != ReminderStatus.Triggered || LeaseId is not null || LeaseExpiresAt is not null)
            Finish(null, true, now);
    }
    // "Feito": closes the task, even before its time.
    public void Done(DateTimeOffset now)
    {
        RequireOpen();
        DoneAt = now; TriggeredAt ??= now; AcknowledgedAt ??= now;
        Status = ReminderStatus.Triggered; LeaseId = null; LeaseExpiresAt = null;
        ClearWaiting();
        if (DueAtUtc == NoDue) NextAttemptAt = DueAtUtc = now;
        Revision++; Touch(now);
    }
    // "Desfazer": the task comes back open but silent, unless its time has not come yet: then it is scheduled again and rings then.
    // A place or return wait that existed before "Feito" was cleared by it and is not restored.
    public void Reopen(DateTimeOffset now)
    {
        if (DoneAt is null) throw new ArgumentException("Esta tarefa não está feita.");
        DoneAt = null; Revision++;
        if (DueAtUtc > now && DueAtUtc != NoDue)
        {
            NextAttemptAt = DueAtUtc; DeliveryUntil = DueAtUtc.AddMinutes(10);
            Generation++; Status = ReminderStatus.Scheduled; TriggeredAt = null; AcknowledgedAt = null; SeenAt = null; OpenedAt = null; Returns = 0;
            LeaseId = null; LeaseExpiresAt = null; ProcessingStartedAt = null; ObserverPostedAt = null;
        }
        else { SeenAt = now; AcknowledgedAt ??= now; }
        Touch(now);
    }
    public void Open(DateTimeOffset now)
    {
        if (TriggeredAt is null) throw new ArgumentException("O lembrete ainda não disparou.");
        if (OpenedAt is null) { OpenedAt = now; Touch(now); }
    }
    public static void ValidatePolicy(string policy) { if (policy is not ("allEligible" or "bestAvailable")) throw new ArgumentException("Política de entrega inválida."); }
    public void SetDeliveryPolicy(string policy) { ValidatePolicy(policy); DeliveryPolicy = policy; }
    public static Reminder ForSeries(ReminderSeries series, RecurrenceInstant item, DateTimeOffset now)
    {
        var reminder = new Reminder(series.Text, item.DueAt, series.TimeZoneId, series.SourceConversationId,
            item.DueAt <= now ? item.DueAt.AddTicks(-1) : now);
        reminder.CreatedAt = reminder.UpdatedAt = now;
        reminder.SeriesId = series.Id; reminder.OccurrenceKey = $"r{series.Revision}:{item.LocalKey}"; reminder.DeliveryPolicy = series.DeliveryPolicy; reminder.Urgent = series.Urgent;
        reminder.ItemsJson = series.ItemsJson;
        return reminder;
    }
    public static Reminder CreateGeographic(Guid occurrenceId, Guid eventId, Guid observerNodeId, string text,
        DateTimeOffset occurredAt, string timeZoneId, DateTimeOffset now, string deliveryPolicy = "allEligible", DateTimeOffset? observerPostedAt = null)
    {
        if (occurrenceId == Guid.Empty || eventId == Guid.Empty || observerNodeId == Guid.Empty) throw new ArgumentException("Evento inválido.");
        var reminder = new Reminder(text, occurredAt, timeZoneId, null, occurredAt.AddTicks(-1));
        reminder.CreatedAt = reminder.UpdatedAt = now;
        reminder.Id = occurrenceId; reminder.SourceEventId = eventId; reminder.ObserverNodeId = observerNodeId;
        reminder.ObserverPostedAt = observerPostedAt; reminder.TriggeredAt = occurredAt; reminder.DeliveryUntil = occurredAt.AddMinutes(5); reminder.SetDeliveryPolicy(deliveryPolicy); return reminder;
    }
    public void Snooze(DateTimeOffset now, int minutes)
    {
        if (minutes is < 1 or > 1440) throw new ArgumentException("Esta ocorrência não pode ser adiada.");
        SnoozeTo(now, now.AddMinutes(minutes));
    }
    // Any open task can be moved; a new Generation makes the server withdraw the old copy.
    public void SnoozeTo(DateTimeOffset now, DateTimeOffset due)
    {
        if (!IsOpen || due <= now) throw new ArgumentException("Esta ocorrência não pode ser adiada.");
        DueAtUtc = NextAttemptAt = due.ToUniversalTime(); DeliveryUntil = DueAtUtc.AddMinutes(10);
        Generation++; Revision++; Status = ReminderStatus.Scheduled; TriggeredAt = null; AcknowledgedAt = null; SeenAt = null; OpenedAt = null;
        Returns = 0; ClearWaiting();
        LeaseId = null; LeaseExpiresAt = null; ProcessingStartedAt = null; ObserverPostedAt = null; Touch(now);
    }
    public void CancelFutureForSeries(DateTimeOffset now, bool exception = false)
    {
        if (TriggeredAt is null && Status is (ReminderStatus.Scheduled or ReminderStatus.Paused))
        {
            Status = ReminderStatus.Cancelled; CancelledAt = now; ClearWaiting(); // a place wait must end, so its rule is released on the phone
            // Cancelling a series must retain an explicit occurrence tombstone.
            IsException |= exception; Revision++; Touch(now);
        }
    }
    public void PauseFutureForSeries(DateTimeOffset now)
    {
        if (TriggeredAt is null && Status == ReminderStatus.Scheduled)
        {
            Status = ReminderStatus.Paused; Revision++; Touch(now);
        }
    }
    public void ResumeFutureForSeries(DateTimeOffset now)
    {
        if (Status != ReminderStatus.Paused || TriggeredAt is not null) return;
        // Explicit overrides and snoozes keep their identity and deadline. Normal
        // calendar rows are replaced using the resumed series revision instead.
        if (DueAtUtc > now && (IsException || Generation > 1)) Status = ReminderStatus.Scheduled;
        else { Status = ReminderStatus.Cancelled; CancelledAt = now; }
        Revision++; Touch(now);
    }

}

public sealed class ShoppingOutcome
{
    public List<string> Added { get; } = [];
    public List<string> Duplicates { get; } = [];
    public List<string> Removed { get; } = [];
    public List<string> Ticked { get; } = [];
    public List<string> Unticked { get; } = [];
    public List<string> Missing { get; } = [];
    public int Cleared { get; set; }
    public IReadOnlyList<ReminderItem> Items { get; set; } = [];
}
