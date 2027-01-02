// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Globalization;
using System.Text.RegularExpressions;
using Aegis.Application.Observability;
using Aegis.Application.Runtime;
using Aegis.Domain.Entities;

namespace Aegis.Application.Reminders;

public sealed class ReminderService(IReminderStore store, TimeProvider clock, AegisMetrics metrics)
{
    public Task<string?> GetContextAsync(Guid conversationId, CancellationToken ct) => store.GetContextAsync(conversationId, clock.GetUtcNow(), ct);
    public async Task<Reminder> CreateAsync(Guid conversationId, string text, string? dueAt, CancellationToken ct, string? timeZoneId = null, string deliveryPolicy = "allEligible", bool urgent = false, IReadOnlyList<string>? items = null)
    {
        Reminder.ValidatePolicy(deliveryPolicy);
        var due = dueAt is null ? (DateTimeOffset?)null : ParseInstant(dueAt);
        var zone = ValidateTimeZone(timeZoneId ?? RuntimeContextProvider.ReferenceTimeZoneId);
        // A task without a time never rings, so it does not need a device.
        if (due is not null && !await store.HasNotificationNodeAsync(ct))
            throw new ReminderException("notifications_unavailable", "Nenhum Node ativo tem notification.show@1. Pareie e habilite notificações em um Node da Aegis e peça o lembrete novamente; ele ainda não foi criado.");
        var reminder = due is null ? Reminder.Untimed(text, zone, conversationId, clock.GetUtcNow()) : new Reminder(text, due.Value, zone, conversationId, clock.GetUtcNow());
        reminder.SetDeliveryPolicy(deliveryPolicy); reminder.SetUrgent(urgent, clock.GetUtcNow(), touch: false);
        if (items is { Count: > 0 }) reminder.SetItems(items);
        await store.AddAsync(reminder, ct);
        metrics.RemindersCreated.Add(1);
        return reminder;
    }
    // The shopping list: finds or creates the one open task without a time called "Lista de compras", applies the change by item text and answers in one short sentence.
    private static readonly SemaphoreSlim ShoppingGate = new(1, 1); // two first adds at once must not make two lists (one server process; a unique index would need a migration)
    public async Task<(Reminder? List, string Say)> ShoppingAsync(Guid? conversationId, string action, IReadOnlyList<string> texts, CancellationToken ct, bool exact = false)
    {
        await ShoppingGate.WaitAsync(ct);
        try { return await ShoppingLockedAsync(conversationId, action, texts, exact, ct); } finally { ShoppingGate.Release(); }
    }
    private async Task<(Reminder? List, string Say)> ShoppingLockedAsync(Guid? conversationId, string action, IReadOnlyList<string> texts, bool exact, CancellationToken ct)
    {
        var id = await store.FindShoppingListAsync(ct);
        if (id is null && action != "add") return (null, "A lista de compras está vazia.");
        ShoppingOutcome outcome = null!;
        Reminder list;
        if (id is null)
        {
            list = Reminder.Untimed(Reminder.ShoppingTitle, RuntimeContextProvider.ReferenceTimeZoneId, conversationId, clock.GetUtcNow());
            outcome = list.ApplyShopping(action, texts, clock.GetUtcNow(), exact);
            await store.AddAsync(list, ct);
        }
        else list = await store.LockedAsync(id.Value, r => { outcome = r.ApplyShopping(action, texts, clock.GetUtcNow(), exact); return Task.FromResult(r); }, ct);
        return (list, ShoppingSay(action, outcome));
    }
    private static string Join(IReadOnlyList<string> l) => l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " e " + l[^1];
    // By voice she never reads 30 items: how many are missing and the first few.
    public static string ShoppingSay(string action, ShoppingOutcome o)
    {
        var say = new List<string>();
        if (o.Added.Count > 0) say.Add($"Anotei {Join(o.Added)}.");
        if (o.Duplicates.Count > 0) say.Add($"{Join(o.Duplicates)} já {(o.Duplicates.Count > 1 ? "estavam" : "estava")} na lista.");
        if (o.Removed.Count > 0) say.Add($"Tirei {Join(o.Removed)}.");
        if (o.Ticked.Count > 0) say.Add($"Marquei {Join(o.Ticked)}.");
        if (o.Unticked.Count > 0) say.Add($"Voltei {Join(o.Unticked)} para a lista.");
        if (o.Missing.Count > 0) say.Add($"Não achei {Join(o.Missing)} na lista.");
        if (action == "clear_done") say.Add(o.Cleared > 0 ? $"Limpei {o.Cleared} {(o.Cleared > 1 ? "comprados" : "comprado")}." : "Não há nada comprado para limpar.");
        var pending = o.Items.Where(i => !i.Done).Select(i => i.Text).ToList();
        if (action == "show" || say.Count == 0 || action == "clear_done")
            say.Add(pending.Count == 0 ? "A lista está vazia." : pending.Count <= 5 ? $"{(pending.Count == 1 ? "Falta" : "Faltam")} {Join(pending)}." : $"Faltam {pending.Count} itens: {string.Join(", ", pending.Take(3))} e mais {pending.Count - 3}.");
        return string.Join(' ', say);
    }
    // The shopping list is changed only by shopping_list: no time, no "Feito", no cancel, no snooze from the ordinary reminder tools.
    public const string ShoppingRefusal = "Esta é a lista de compras: ela não tem horário e não se conclui, adia ou cancela por aqui. Use shopping_list.";
    public Task<bool> IsShoppingAsync(Guid id, CancellationToken ct) => store.LockedAsync(id, r => Task.FromResult(r.IsShopping), ct);
    public async Task<IReadOnlyList<Reminder>> ListAsync(Guid conversationId, string? from, string? to, int limit, CancellationToken ct, string state = "open")
    {
        if (limit is < 1 or > 50) throw new ArgumentException("O limite deve estar entre 1 e 50.");
        if (state is not ("open" or "scheduled")) throw new ArgumentException("state deve ser open ou scheduled.");
        var start = from is null ? (DateTimeOffset?)null : ParseInstant(from);
        var end = to is null ? (DateTimeOffset?)null : ParseInstant(to);
        if (start is not null && end is not null && start >= end) throw new ArgumentException("Intervalo inválido.");
        var reminders = await store.ListAsync(start, end, limit + 1, state, clock.GetUtcNow(), ct);
        await store.RememberAsync(conversationId, reminders.Take(limit).ToArray(), "reminder_list", clock.GetUtcNow(), ct);
        return reminders;
    }
    public async Task<Reminder> ChangeAsync(Guid conversationId, Guid id, string? text, string? dueAt, bool cancel, CancellationToken ct, string? timeZoneId = null, bool? urgent = null, IReadOnlyList<string>? items = null)
    {
        if (!await store.WasObservedAsync(conversationId, id, clock.GetUtcNow(), ct))
            throw new ReminderException("invalid_tool_arguments", "Referência não observada ou expirada. Consulte reminder_list; se houver múltiplos alvos possíveis, pergunte qual deles.");
        if (timeZoneId is not null && dueAt is null) throw new ArgumentException("Para alterar o timezone, informe também dueAt.");
        var zone = timeZoneId is null ? null : ValidateTimeZone(timeZoneId);
        var due = dueAt is null ? (DateTimeOffset?)null : ParseInstant(dueAt);
        var changed = true;
        var result = await store.LockedAsync(id, reminder =>
        {
            if (reminder.IsShopping) throw new ReminderException("shopping_list", ShoppingRefusal);
            if (cancel) { changed = reminder.Status != ReminderStatus.Cancelled; reminder.Cancel(clock.GetUtcNow()); }
            else reminder.Update(text, due, clock.GetUtcNow(), zone, urgent, items);
            return Task.FromResult(reminder);
        }, ct);
        if (changed) { if (cancel) metrics.RemindersCancelled.Add(1); else metrics.RemindersUpdated.Add(1); }
        await store.RememberAsync(conversationId, [result], cancel ? "reminder_cancel" : "reminder_update", clock.GetUtcNow(), ct);
        return result;
    }
    public async Task<Reminder> ReloadAsync(Guid conversationId, Guid id, string tool, CancellationToken ct)
    {
        var current = await store.LockedAsync(id, r => Task.FromResult(r), ct);
        await store.RememberAsync(conversationId, [current], tool, clock.GetUtcNow(), ct);
        return current;
    }
    public async Task EnsureObservedAsync(Guid conversationId, Guid reminderId, CancellationToken ct)
    {
        if (!await store.WasObservedAsync(conversationId, reminderId, clock.GetUtcNow(), ct)) throw new ReminderException("invalid_tool_arguments", "Consulte reminder_list; use referência observada e esclareça ambiguidades.");
    }
    private static string ValidateTimeZone(string zone)
    {
        if (string.IsNullOrWhiteSpace(zone) || zone.Length > 100) throw new ArgumentException("Timezone inválido.");
        try { return TimeZoneInfo.FindSystemTimeZoneById(zone).Id; }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { throw new ArgumentException("Timezone desconhecido."); }
    }
    public static DateTimeOffset ParseInstant(string value)
    {
        if (!Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant) ||
            !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
            throw new ArgumentException("Use RFC3339 com offset explícito, por exemplo 2026-10-01T18:00:00-03:00.");
        return instant.ToUniversalTime();
    }
    public static object View(Reminder r) => new { reminderId = r.Id, text = r.Text, dueAt = r.DueAtUtc == Reminder.NoDue ? (DateTimeOffset?)null : r.DueAtUtc, timeZoneId = r.TimeZoneId, status = r.Status.ToString(), r.SeriesId, r.Revision, r.Generation, r.DeliveryPolicy, r.AcknowledgedAt, r.OpenedAt, r.TriggeredAt, r.DeliveryUntil,
        phase = r.Phase, shopping = r.IsShopping, seenAt = r.SeenAt, doneAt = r.DoneAt, urgent = r.Urgent, returnAt = r.ReturnAt, returns = r.Returns, waitLabel = r.WaitLabel, wakeAt = r.WakeAt,
        items = r.ItemsShown.Select((i, n) => new { number = n + 1, text = i.Text, done = i.Done }) };
}
public sealed class ReminderException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
