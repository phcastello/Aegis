using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Prompts;
using Aegis.Application.Voice;
using Aegis.Domain.Entities;

namespace Aegis.Application.Reminders;

public interface IReminderSpeechResolver
{
    Task<string> ResolveAsync(ChatMessage message, string original, CancellationToken ct);
}

public static class SpokenReminderMessage
{
    public const string Prefix = "Lembrete: ";

    internal static JsonElement ToolSchema(string json)
    {
        var schema = JsonNode.Parse(json)!.AsObject();
        var properties = schema["properties"]!.AsObject();
        properties["text"]!["description"] = "Planeje text e spokenFrame juntos. O cartão precisa comunicar por si só a ação, o assunto e as condições, em tom neutro. Quando o cartão completar uma oração falada, use a flexão, inicial minúscula e pontuação que se encaixem nessa oração. Para um recado ditado, copie literalmente.";
        properties["spokenFrame"] = new JsonObject
        {
            ["type"] = "string",
            ["maxLength"] = 160,
            ["description"] = AegisTone.NeutralStyle + "\n" + """
                Ao criar ou editar o conteúdo, fale diretamente com a pessoa numa frase que faça lembrar daquela tarefa específica.
                Insira {texto} exatamente uma vez. Construa uma oração em que o trecho do cartão complete o que você está dizendo.
                Dê contexto à tarefa com uma abertura neutra. Escolha as palavras para esta ocasião sem usar um chamado como "ei".
                Leia mentalmente a fala inteira e confira a concordância e a pontuação. Evite títulos ou preâmbulos seguidos de dois-pontos.
                Não repita a ação, condição ou horário já presentes no cartão. Para recado ditado, preserve o trecho literal.
                Use {texto} sozinho se pedirem para dizer só aquelas palavras. Não atribua o pedido ao ouvinte,
                não presuma o nome e não acrescente horário, urgência, compromisso ou fatos. Omita ao alterar só o agendamento.
                """
        };
        return JsonSerializer.SerializeToElement(schema);
    }

    public static string Compose(Reminder reminder) => Compose(reminder.Text, reminder.SpokenFrame);

    public static string Compose(string text, string? frame)
    {
        if (frame is null || AegisTone.HasEmotiveOpening(frame) || frame.Contains('!') || frame.Contains('！')) return text;
        var slot = frame.IndexOf(Reminder.SpeechPlaceholder, StringComparison.Ordinal);
        var prefix = frame[..slot];
        // A generated lead can echo the entire task immediately before its placeholder.
        // Keep the user's own wording at the insertion point, including punctuation.
        var task = text.TrimEnd(' ', '.', '!', '?', '…');
        var lead = prefix.TrimEnd(' ', '.', ':', ',', ';', '!', '?', '…', '—', '–');
        if (task.Length > 0 && lead.EndsWith(task, StringComparison.OrdinalIgnoreCase))
        {
            var start = lead.Length - task.Length;
            if (start == 0 || !char.IsLetterOrDigit(lead[start - 1])) prefix = lead[..start];
        }
        var suffix = frame[(slot + Reminder.SpeechPlaceholder.Length)..];
        if (suffix.StartsWith('.') && text[^1] is '.' or '!' or '?') suffix = suffix[1..];
        return prefix + text + suffix;
    }

    internal static (string Text, bool NeedsFrame)? Read(ChatMessage message)
    {
        if (!message.IsProactive || !message.Content.StartsWith(Prefix, StringComparison.Ordinal) ||
            message.MetadataJson is not { } metadata)
            return null;

        try
        {
            using var json = JsonDocument.Parse(metadata);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("spokenReminder", out var notice) &&
                notice.ValueKind == JsonValueKind.Object &&
                notice.TryGetProperty("reminderId", out var id) && id.ValueKind == JsonValueKind.String &&
                id.TryGetGuid(out var reminderId) && reminderId != Guid.Empty)
            {
                if (notice.TryGetProperty("speechText", out var speech) && speech.ValueKind == JsonValueKind.String &&
                    speech.GetString() is { Length: > 0 } frozen)
                    return (frozen, false);
                if (notice.TryGetProperty("unframedText", out var raw) && raw.ValueKind == JsonValueKind.String &&
                    raw.GetString() is { Length: > 0 } original)
                    return (original, true);
                return (new SpeechTextFilter().Append(message.Content[Prefix.Length..]), false);
            }
        }
        catch (JsonException)
        {
            // Messages with unreadable metadata keep their original speech.
        }

        return null;
    }
}
