// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using System.Text.Json.Serialization;
using Aegis.Application.Tools;

namespace Aegis.Application.Trips;

public abstract class TripToolBase(TripService service) : IAegisTool
{
    protected TripService Service => service;
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract JsonElement ParametersSchema { get; }
    protected static JsonElement Schema(string json) => JsonSerializer.Deserialize<JsonElement>(json);
    public async Task<AegisToolResult> ExecuteAsync(JsonElement arguments, ToolExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (arguments.ValueKind != JsonValueKind.Object || arguments.EnumerateObject().Any(p => !ParametersSchema.GetProperty("properties").TryGetProperty(p.Name, out _)))
                throw new ArgumentException("Parâmetros inválidos.");
            if (ParametersSchema.TryGetProperty("required", out var required) && required.EnumerateArray().Any(p => !arguments.TryGetProperty(p.GetString()!, out var v) || v.ValueKind == JsonValueKind.Null))
                throw new ArgumentException("Faltam parâmetros obrigatórios.");
            return new(true, JsonSerializer.Serialize(await RunAsync(arguments, cancellationToken), JsonOptions));
        }
        catch (Exception e) when (e is ArgumentException or JsonException or InvalidOperationException or FormatException)
        {
            return new(false, JsonSerializer.Serialize(new { error = "invalid_tool_arguments", message = "Parâmetros inválidos. " + (e is ArgumentException ? e.Message : "Use os campos do schema.") }, JsonOptions), "invalid_tool_arguments");
        }
    }
    protected abstract Task<object> RunAsync(JsonElement args, CancellationToken ct);
    protected static string? Text(JsonElement args, string name) => args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public sealed class TripSaveTool(TripService service) : TripToolBase(service)
{
    public override string Name => "trip_save";
    public override string Description => "Guarda ou corrige itens da viagem de Pedro (voo, trajeto, hospedagem, reserva) e cria os avisos. Com emailId, copie de email_read (ou do PDF, com attachmentId) os trechos literais (code, place, startQuote, endQuote): o servidor recusa o que não estiver escrito no e-mail. Sem emailId vale a palavra de Pedro. Nunca complete o que não leu. Com itemId, campo omitido fica como está. Horas são do lugar, com o fuso IANA do lugar.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"trip":{"type":"string","maxLength":80,"description":"Nome da viagem, ex. Lisboa. Obrigatório em item novo."},"items":{"type":"array","minItems":1,"maxItems":10,"items":{"type":"object","properties":{"itemId":{"type":"string"},"kind":{"type":"string","enum":["flight","ground","lodging","other"]},"title":{"type":"string","maxLength":120,"description":"São Paulo → Lisboa, Hotel Aurora"},"place":{"type":"string","maxLength":300,"description":"Endereço, aeroporto ou terminal, como no e-mail."},"code":{"type":"string","maxLength":40,"description":"Localizador ou número da reserva, como no e-mail."},"details":{"type":"string","maxLength":300,"description":"Número do voo, assento etc."},"start":{"type":"string","description":"Hora local do lugar: 2027-01-07T15:00, ou só 2027-01-07 se a hora não está no e-mail."},"startZone":{"type":"string","description":"Fuso IANA do lugar de partida ou entrada."},"startQuote":{"type":"string","maxLength":300,"description":"Trecho literal do e-mail com dia, mês e hora de start."},"end":{"type":"string","description":"Chegada ou saída, mesmo formato de start."},"endZone":{"type":"string","description":"Fuso IANA do lugar de chegada ou saída."},"endQuote":{"type":"string","maxLength":300,"description":"Trecho literal do e-mail com dia, mês e hora de end."},"leadMinutes":{"type":"integer","minimum":0,"maximum":1440,"description":"Minutos antes para o aviso de hora de ir. Padrão: voo 180, ônibus e trem 120, hospedagem 120, demais 60. 0 desliga."},"emailId":{"type":"string","description":"Id do e-mail lido em email_read que comprova o item."},"attachmentId":{"type":"string","description":"Com emailId: PDF anexo (id ou nome do arquivo, de email_read) cujo texto, lido com email_read_attachment, comprova o item."},"cancelled":{"type":"boolean"}},"additionalProperties":false}}},"required":["items"],"additionalProperties":false}""");
    protected override Task<object> RunAsync(JsonElement args, CancellationToken ct) =>
        Service.SaveAsync(Text(args, "trip"), args.GetProperty("items").Deserialize<List<TripItemArgs>>(JsonOptions)!, ct);
}

public sealed class TripShowTool(TripService service) : TripToolBase(service)
{
    public override string Name => "trip_show";
    public override string Description => "Mostra a viagem de Pedro: itens por hora, de onde veio cada um, e o que falta. Use para 'que horas é meu voo' e 'qual o endereço do hotel'. Ao dizer uma hora, diga junto a cidade ou o fuso, como em startSay/endSay (a hora é a do lugar), para ele notar um fuso errado.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"trip":{"type":"string"}},"additionalProperties":false}""");
    protected override Task<object> RunAsync(JsonElement args, CancellationToken ct) => Service.ShowAsync(Text(args, "trip"), ct);
}

public sealed class TripRemoveTool(TripService service) : TripToolBase(service)
{
    public override string Name => "trip_remove";
    public override string Description => "Apaga itens da viagem (itemIds) ou a viagem inteira (trip) e cancela os avisos deles. Só depois de Pedro confirmar uma vez. Não apaga a conversa.";
    public override JsonElement ParametersSchema { get; } = Schema("""{"type":"object","properties":{"itemIds":{"type":"array","maxItems":20,"items":{"type":"string"}},"trip":{"type":"string"}},"additionalProperties":false}""");
    protected override Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        var ids = args.TryGetProperty("itemIds", out var v) ? v.Deserialize<List<Guid>>(JsonOptions)! : [];
        var trip = Text(args, "trip");
        if (ids.Count == 0 && trip is null) throw new ArgumentException("Informe itemIds ou trip.");
        return Service.RemoveAsync(ids, trip, ct);
    }
}
