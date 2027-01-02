// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
namespace Aegis.Application.Reminders;

public abstract class ReminderSeriesToolBase : IAegisTool
{
    protected static JsonElement Schema(string value) => JsonSerializer.Deserialize<JsonElement>(value);
    protected static AegisToolResult Ok(object data) => new(true, JsonSerializer.Serialize(data, ReminderRecurrenceRule.JsonOptions));
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract JsonElement ParametersSchema { get; }
    public async Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (arguments.ValueKind != JsonValueKind.Object || arguments.EnumerateObject().Any(p => !ParametersSchema.GetProperty("properties").TryGetProperty(p.Name, out _))) throw new ArgumentException("Campos desconhecidos.");
            if (ParametersSchema.TryGetProperty("required", out var required) && required.EnumerateArray().Any(p => !arguments.TryGetProperty(p.GetString()!, out var value) || value.ValueKind == JsonValueKind.Null)) throw new ArgumentException("Campos obrigatórios ausentes.");
            return await Run(arguments, context, cancellationToken);
        }
        catch (ReminderException e) { return new(false, JsonSerializer.Serialize(new { error = e.Code, message = e.Message }), e.Code); }
        catch (Exception e) when (e is ArgumentException or JsonException or InvalidOperationException or TimeZoneNotFoundException or InvalidTimeZoneException or FormatException)
        { return new(false, JsonSerializer.Serialize(new { error = "invalid_tool_arguments", message = "Regra ou referência inválida. Consulte a lista, use IDs e revisão observados e esclareça alvos ambíguos." }), "invalid_tool_arguments"); }
    }
    protected abstract Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct);
    protected const string RuleSchema = """{"type":"object","properties":{"frequency":{"type":"string","enum":["daily","weekly","monthly","yearly"]},"interval":{"type":"integer","minimum":1,"maximum":365},"localTime":{"type":"string","description":"Hora local HH:mm no timezone da série."},"startDate":{"type":"string","description":"Data-base YYYY-MM-DD; intervalos semanais começam segunda-feira."},"weekdays":{"type":"array","items":{"type":"integer","minimum":1,"maximum":7}},"monthDay":{"type":"integer","minimum":1,"maximum":31,"description":"Dia inexistente pula aquele mês; último dia é regra distinta."},"month":{"type":"integer","minimum":1,"maximum":12,"description":"Só em yearly, com monthDay. 29/02 pula os anos comuns."},"moreTimes":{"type":"array","items":{"type":"string"},"maxItems":5,"description":"Outros horários HH:mm do mesmo dia, além de localTime ('remédio às 8, 14 e 20')."},"lastDay":{"type":"boolean"},"untilDate":{"type":"string"},"count":{"type":"integer","minimum":1,"maximum":10000}},"required":["frequency","interval","localTime","startDate"],"additionalProperties":false}""";
}
public sealed class ReminderSeriesCreateTool(ReminderSeriesService service) : ReminderSeriesToolBase
{
    public override string Name => "reminder_series_create";
    public override string Description => "Cria uma série de lembretes após pedido explícito, como todo dia às oito, a cada três dias, semanal nos dias selecionados, mensal no dia 5 ou último dia do mês, anual (um 12 de março por ano: yearly com month e monthDay), vários horários por dia (localTime mais moreTimes). Envie regra estruturada, nunca cron. Use timezone IANA, data-base e hora local. Se horário/alvo realmente ambíguo, esclareça; não peça confirmação extra para pedido suficiente. count ou untilDate encerram; omitir ambos = sem fim. Dia 31 pula meses sem31 e deve ser explicado. Não cria automação geográfica. Lembretes pessoais vão a todos dispositivos habilitados por padrão, sem áudio em broadcast.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"text":{"type":"string","minLength":1,"maxLength":600,"description":"Escreva a tarefa como uma frase curta que possa ser falada diretamente a cada disparo. Evite títulos e menções à recorrência. Mantenha os detalhes e condições do pedido. Se o usuário pedir um texto exato, use-o literalmente."},"timeZoneId":{"type":"string"},"deliveryPolicy":{"type":"string","enum":["allEligible","bestAvailable"]},"urgent":{"type":"boolean","description":"Insiste até o usuário responder. Verdadeiro só se ele pedir insistência ou se esquecer causar prejuízo em poucas horas (algo no freezer ou no fogo, remédio, buscar alguém). Na dúvida, omita."},"items":{"type":"array","maxItems":20,"items":{"type":"string","minLength":1,"maxLength":80},"description":"Várias tarefas no mesmo pedido: text é o título curto e cada item uma frase curta. Cada disparo nasce com tudo desmarcado."},"rule":RULE},"required":["text","timeZoneId","rule"],"additionalProperties":false}""".Replace("RULE", RuleSchema));
    private sealed record Args(string Text, string TimeZoneId, ReminderRecurrenceRule Rule, string DeliveryPolicy = "allEligible", bool Urgent = false, string[]? Items = null);
    protected override async Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    { var a = arguments.Deserialize<Args>(ReminderRecurrenceRule.JsonOptions)!; return Ok(ReminderSeriesService.View(await service.CreateAsync(context.ConversationId, a.Text, a.TimeZoneId, a.Rule, a.DeliveryPolicy, ct, a.Urgent, a.Items))); }
}
public sealed class ReminderSeriesListTool(ReminderSeriesService service) : ReminderSeriesToolBase
{
    public override string Name => "reminder_series_list";
    public override string Description => "Lista uma página de até100 séries recorrentes reais e registra somente seus IDs/revisões observados por30min. Se hasMore=true, consulte novamente com offset=nextOffset antes de afirmar que não há outra série/alvo; primeira página usa offset0. Use antes de mudar/pausar/retomar/pular/cancelar uma série não observada. Lembretes únicos e ocorrências são reminder_list. Não invente ID; esclareça múltiplos alvos.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"offset":{"type":"integer","minimum":0,"maximum":1000000}},"additionalProperties":false}""");
    private sealed record Args(int Offset = 0);
    protected override async Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    { var args = arguments.Deserialize<Args>(ReminderRecurrenceRule.JsonOptions)!; return Ok(ReminderSeriesService.PageView(await service.PageAsync(context.ConversationId, args.Offset, ct))); }
}
public sealed class ReminderSeriesChangeTool(ReminderSeriesService service) : ReminderSeriesToolBase
{
    public override string Name => "reminder_series_change";
    public override string Description => "Altera séries observadas (1 a 20 seriesIds de reminder_series_list): operation update (só uma série), pause, resume, skip ou cancel. 'Pausa esse lembrete diário', 'pula o próximo', 'muda a série para nove' afetam série; 'adia só hoje' usa reminder_action. O servidor usa a revisão atual. Alteração afeta futuras, preserva ocorrências disparadas; retomada ignora atrasados da pausa. Ao editar rule envie regra completa observada com campos desejados alterados, sem cron. Um erro não desfaz os outros: confira results.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"seriesIds":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":20},"operation":{"type":"string","enum":["update","pause","resume","skip","cancel"]},"text":{"type":"string"},"rule":RULE,"deliveryPolicy":{"type":"string","enum":["allEligible","bestAvailable"]},"urgent":{"type":"boolean","description":"Insiste até o usuário responder. Verdadeiro só se ele pedir insistência ou se esquecer causar prejuízo em poucas horas (algo no freezer ou no fogo, remédio, buscar alguém). Na dúvida, omita."},"items":{"type":"array","maxItems":20,"items":{"type":"string","minLength":1,"maxLength":80},"description":"Lista completa de itens da série; [] remove."}},"required":["seriesIds","operation"],"additionalProperties":false}""".Replace("RULE", RuleSchema));
    private sealed record Args(Guid[] SeriesIds, string Operation, string? Text = null, ReminderRecurrenceRule? Rule = null, string? DeliveryPolicy = null, bool? Urgent = null, string[]? Items = null);
    protected override async Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        var a = arguments.Deserialize<Args>(ReminderRecurrenceRule.JsonOptions)!;
        if (a.SeriesIds.Length is < 1 or > 20 || a.SeriesIds.Distinct().Count() != a.SeriesIds.Length) throw new ArgumentException("Informe de 1 a 20 séries diferentes.");
        if (a.Operation == "update" && a.SeriesIds.Length != 1) throw new ArgumentException("update vale para uma série por vez.");
        var results = new List<object>();
        foreach (var id in a.SeriesIds)
        {
            try
            {
                var item = await service.ChangeCurrentAsync(context.ConversationId, id, 0, a.Operation, a.Text, a.Rule, a.DeliveryPolicy, ct, a.Urgent, a.Items);
                results.Add(new { seriesId = id, applied = true, error = (string?)null, series = (object?)ReminderSeriesService.View(item) });
            }
            catch (Exception e) when (e is ReminderException or ArgumentException or InvalidOperationException)
            { results.Add(new { seriesId = id, applied = false, error = (string?)(e is InvalidOperationException ? "A série mudou; consulte de novo." : e.Message), series = (object?)null }); }
        }
        return Ok(new { results });
    }
}
public sealed class ReminderActionTool(ReminderService reminders, ReminderActionService actions) : ReminderSeriesToolBase
{
    public override string Name => "reminder_action";
    public override string Description => "Responde a uma ou mais tarefas/lembretes observados (até 20): done = Feito, fecha a tarefa; seen = Vi, só cala o aviso e a tarefa segue aberta; snooze = adia, com exatamente um entre minutes (1 a 1440), until (RFC3339 com offset, futuro, até 366 dias) e place (nome ou apelido do lugar: 'quando eu chegar em casa'; vale a próxima chegada, e se ele já está lá, só depois de sair e voltar); reopen = desfaz um Feito; tick/untick = marca ou desmarca itens (items, números a partir de 1, um único lembrete; o último item marcado fecha a tarefa); cancel = cancela. Use reminderId de reminder_list; o servidor usa o estado atual. Um erro não desfaz os outros: confira results.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"reminderIds":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":20},"action":{"type":"string","enum":["done","seen","snooze","reopen","cancel","tick","untick"]},"minutes":{"type":"integer","minimum":1,"maximum":1440,"description":"Só com snooze, no lugar de until."},"place":{"type":"string","maxLength":100,"description":"Só com snooze, no lugar de minutes e until: lugar cadastrado onde ele vai chegar."},"until":{"type":"string","description":"Só com snooze, no lugar de minutes: instante absoluto RFC3339 com offset, ex. 2027-01-02T20:00:00-03:00. Hoje à noite = 20h; amanhã = 9h."},"items":{"type":"array","items":{"type":"integer","minimum":1,"maximum":20},"minItems":1,"maxItems":20,"description":"Só com tick/untick: números dos itens, a partir de 1, como em reminder_list."}},"required":["reminderIds","action"],"additionalProperties":false}""");
    private sealed record Args(Guid[] ReminderIds, string Action, int? Minutes = null, string? Until = null, int[]? Items = null, string? Place = null);
    protected override async Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        var a = arguments.Deserialize<Args>(ReminderRecurrenceRule.JsonOptions)!;
        if (a.ReminderIds.Length is < 1 or > 20 || a.ReminderIds.Distinct().Count() != a.ReminderIds.Length) throw new ArgumentException("Informe de 1 a 20 lembretes diferentes.");
        if ((a.Minutes is not null || a.Until is not null || a.Place is not null) && a.Action != "snooze") throw new ArgumentException("minutes, until e place só valem com snooze.");
        var ticks = a.Action is "tick" or "untick";
        if (ticks && (a.Items is null || a.ReminderIds.Length != 1) || !ticks && a.Items is not null) throw new ArgumentException("items vale só com tick ou untick, e para um único lembrete.");
        if (a.Action == "snooze" && new object?[] { a.Minutes, a.Until, a.Place }.Count(x => x is not null) != 1) throw new ArgumentException("snooze exige exatamente um entre minutes, until e place.");
        if (a.Place is not null && a.ReminderIds.Length != 1) throw new ArgumentException("place vale para um único lembrete.");
        var until = a.Until is null ? (DateTimeOffset?)null : ReminderService.ParseInstant(a.Until);
        var results = new List<object>();
        foreach (var id in a.ReminderIds)
        {
            try
            {
                if (await reminders.IsShoppingAsync(id, ct)) throw new ReminderException("shopping_list", ReminderService.ShoppingRefusal + " Ela ficou como estava.");
                await reminders.EnsureObservedAsync(context.ConversationId, id, ct);
                var applied = true;
                if (a.Action == "cancel") await reminders.ChangeAsync(context.ConversationId, id, null, null, true, ct);
                else applied = (await actions.ApplyCurrentAsync(id, a.Action == "seen" ? "acknowledge" : a.Action, a.Minutes ?? 10, ct, until, a.Items, a.Place)).Applied;
                var current = await reminders.ReloadAsync(context.ConversationId, id, "reminder_action", ct);
                results.Add(applied ? new { reminderId = id, applied, error = (string?)null, reminder = ReminderService.View(current), note = a.Place is null ? null : "Vale a próxima chegada; se ele já está lá, só depois de sair e voltar." }
                    : new { reminderId = id, applied, error = (string?)"Não foi possível: a tarefa já mudou ou foi respondida.", reminder = ReminderService.View(current), note = (string?)null });
            }
            catch (Exception e) when (e is ReminderException or ArgumentException)
            { results.Add(new { reminderId = id, applied = false, error = (string?)e.Message, reminder = (object?)null, note = (string?)null }); }
        }
        return Ok(new { results });
    }
}
