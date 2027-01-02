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
    protected const string RuleSchema = """{"type":"object","properties":{"frequency":{"type":"string","enum":["daily","weekly","monthly"]},"interval":{"type":"integer","minimum":1,"maximum":365},"localTime":{"type":"string","description":"Hora local HH:mm no timezone da série."},"startDate":{"type":"string","description":"Data-base YYYY-MM-DD; intervalos semanais começam segunda-feira."},"weekdays":{"type":"array","items":{"type":"integer","minimum":1,"maximum":7}},"monthDay":{"type":"integer","minimum":1,"maximum":31,"description":"Dia inexistente pula aquele mês; último dia é regra distinta."},"lastDay":{"type":"boolean"},"untilDate":{"type":"string"},"count":{"type":"integer","minimum":1,"maximum":10000}},"required":["frequency","interval","localTime","startDate"],"additionalProperties":false}""";
}
public sealed class ReminderSeriesCreateTool(ReminderSeriesService service) : ReminderSeriesToolBase
{
    public override string Name => "reminder_series_create";
    public override string Description => "Cria uma série de lembretes após pedido explícito, como todo dia às oito, a cada três dias, semanal nos dias selecionados, mensal no dia 5 ou último dia do mês. Envie regra estruturada, nunca cron. Use timezone IANA, data-base e hora local. Se horário/alvo realmente ambíguo, esclareça; não peça confirmação extra para pedido suficiente. count ou untilDate encerram; omitir ambos = sem fim. Dia 31 pula meses sem31 e deve ser explicado. Não cria automação geográfica. Lembretes pessoais vão a todos dispositivos habilitados por padrão, sem áudio em broadcast.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"text":{"type":"string","minLength":1,"maxLength":600,"description":"Escreva a tarefa como uma frase curta que possa ser falada diretamente a cada disparo. Evite títulos e menções à recorrência. Mantenha os detalhes e condições do pedido. Se o usuário pedir um texto exato, use-o literalmente."},"timeZoneId":{"type":"string"},"deliveryPolicy":{"type":"string","enum":["allEligible","bestAvailable"]},"urgent":{"type":"boolean","description":"Insiste até o usuário responder. Verdadeiro só se ele pedir insistência ou se esquecer causar prejuízo em poucas horas (algo no freezer ou no fogo, remédio, buscar alguém). Na dúvida, omita."},"rule":RULE},"required":["text","timeZoneId","rule"],"additionalProperties":false}""".Replace("RULE", RuleSchema));
    private sealed record Args(string Text, string TimeZoneId, ReminderRecurrenceRule Rule, string DeliveryPolicy = "allEligible", bool Urgent = false);
    protected override async Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    { var a = arguments.Deserialize<Args>(ReminderRecurrenceRule.JsonOptions)!; return Ok(ReminderSeriesService.View(await service.CreateAsync(context.ConversationId, a.Text, a.TimeZoneId, a.Rule, a.DeliveryPolicy, ct, a.Urgent))); }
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
    public override string Description => "Altera uma série observada: operation update,pause,resume,skip,cancel. 'Pausa esse lembrete diário', 'pula o próximo', 'muda a série para nove' afetam série; 'adia só hoje' usa reminder_action. Use seriesId e expectedRevision reais observados e esclareça ambiguidade. Alteração afeta futuras, preserva ocorrências disparadas; retomada ignora atrasados da pausa. Ao editar rule envie regra completa observada com campos desejados alterados, sem cron.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"seriesId":{"type":"string"},"expectedRevision":{"type":"integer","minimum":1},"operation":{"type":"string","enum":["update","pause","resume","skip","cancel"]},"text":{"type":"string"},"rule":RULE,"deliveryPolicy":{"type":"string","enum":["allEligible","bestAvailable"]},"urgent":{"type":"boolean","description":"Insiste até o usuário responder. Verdadeiro só se ele pedir insistência ou se esquecer causar prejuízo em poucas horas (algo no freezer ou no fogo, remédio, buscar alguém). Na dúvida, omita."}},"required":["seriesId","expectedRevision","operation"],"additionalProperties":false}""".Replace("RULE", RuleSchema));
    private sealed record Args(Guid SeriesId, int ExpectedRevision, string Operation, string? Text = null, ReminderRecurrenceRule? Rule = null, string? DeliveryPolicy = null, bool? Urgent = null);
    protected override async Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    { var a = arguments.Deserialize<Args>(ReminderRecurrenceRule.JsonOptions)!; return Ok(ReminderSeriesService.View(await service.ChangeAsync(context.ConversationId, a.SeriesId, a.ExpectedRevision, a.Operation, a.Text, a.Rule, a.DeliveryPolicy, ct, a.Urgent))); }
}
public sealed class ReminderActionTool(ReminderService reminders, ReminderActionService actions) : ReminderSeriesToolBase
{
    public override string Name => "reminder_action";
    public override string Description => "Responde a uma ou mais tarefas/lembretes observados (até 20): done = Feito, fecha a tarefa; seen = Vi, só cala o aviso e a tarefa segue aberta; snooze = adia (minutes, padrão 10); reopen = desfaz um Feito; cancel = cancela. Use reminderId de reminder_list; o servidor usa o estado atual. Um erro não desfaz os outros: confira results.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"reminderIds":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":20},"action":{"type":"string","enum":["done","seen","snooze","reopen","cancel"]},"minutes":{"type":"integer","minimum":1,"maximum":1440,"description":"Só com snooze."}},"required":["reminderIds","action"],"additionalProperties":false}""");
    private sealed record Args(Guid[] ReminderIds, string Action, int? Minutes = null);
    protected override async Task<AegisToolResult> Run(JsonElement arguments, ToolExecutionContext context, CancellationToken ct)
    {
        var a = arguments.Deserialize<Args>(ReminderRecurrenceRule.JsonOptions)!;
        if (a.ReminderIds.Length is < 1 or > 20 || a.ReminderIds.Distinct().Count() != a.ReminderIds.Length) throw new ArgumentException("Informe de 1 a 20 lembretes diferentes.");
        if (a.Minutes is not null && a.Action != "snooze") throw new ArgumentException("minutes só vale com snooze.");
        var results = new List<object>();
        foreach (var id in a.ReminderIds)
        {
            try
            {
                await reminders.EnsureObservedAsync(context.ConversationId, id, ct);
                var applied = true;
                if (a.Action == "cancel") await reminders.ChangeAsync(context.ConversationId, id, null, null, true, ct);
                else applied = (await actions.ApplyCurrentAsync(id, a.Action == "seen" ? "acknowledge" : a.Action, a.Minutes ?? 10, ct)).Applied;
                var current = await reminders.ReloadAsync(context.ConversationId, id, "reminder_action", ct);
                results.Add(applied ? new { reminderId = id, applied, error = (string?)null, reminder = ReminderService.View(current) }
                    : new { reminderId = id, applied, error = (string?)"Não foi possível: a tarefa já mudou ou foi respondida.", reminder = ReminderService.View(current) });
            }
            catch (Exception e) when (e is ReminderException or ArgumentException)
            { results.Add(new { reminderId = id, applied = false, error = (string?)e.Message, reminder = (object?)null }); }
        }
        return Ok(new { results });
    }
}
