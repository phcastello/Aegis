// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aegis.Application.Llm;

// The provider's HTTP refusal, kept with its error body so the owner can be told why.
public sealed class ProviderHttpException(int status, string? body)
    : HttpRequestException($"Model request failed with HTTP {status}.", null, (System.Net.HttpStatusCode)status)
{
    public int Status { get; } = status;
    public string? Body { get; } = body;
}

// message: what the owner reads (also spoken, so it stays short). errorType and reason go to the audit row.
public sealed record ProviderError(string Message, string ErrorType, string Reason);

public static class ProviderErrors
{
    public const string TemporaryMessage = "Tive um problema para responder agora. Tenta de novo em alguns segundos.";
    private const string Overloaded = "O serviço do modelo está sobrecarregado agora. Tenta de novo daqui a pouco.";
    private const string Unavailable = "O serviço do modelo está com falha temporária. Tenta de novo daqui a pouco.";
    private const string Slow = "O modelo demorou demais para responder. Tenta de novo daqui a pouco.";
    private const string Refused = "Enviar de novo igual não vai resolver.";
    private const int MaxTextLength = 160;

    public static ProviderError Describe(Exception error) =>
        error is ProviderHttpException http ? Describe(http.Status, http.Body, error)
        : Describe(null, null, error);

    public static ProviderError Describe(int? status, string? body, Exception? error)
    {
        var (type, providerMessage) = ReadErrorBody(body);
        var text = Clean(providerMessage);
        var lower = $"{type} {providerMessage}".ToLowerInvariant();
        var audit = status is { } code ? $"HTTP {code}: {text}" : text ?? error?.GetType().Name ?? "model_request_failed";
        var errorType = type ?? (status is { } s ? $"http_{s}" : error?.GetType().FullName ?? "unknown");

        string message;
        if (status is 429 or 529 || type is "overloaded_error" or "rate_limit_error")
            message = Overloaded;
        else if (status is >= 500 and <= 599 || type is "api_error")
            message = Unavailable;
        else if (error is TimeoutException || error is TaskCanceledException)
            message = Slow;
        else if (Cause(lower, status) is { } known)
            message = known;
        else if (status is { } permanent && permanent is >= 400 and < 500)
            message = $"O modelo recusou este pedido: {text ?? "sem detalhe"}. {Refused}";
        else
            message = TemporaryMessage;

        return new ProviderError(message, errorType, audit);
    }

    // The account cannot pay, whatever the status (Anthropic answers 400 for it): the same request may work elsewhere.
    public static bool IsOutOfCredit(ProviderHttpException error)
    {
        var (type, message) = ReadErrorBody(error.Body);
        return error.Status == 402 || NoCredit($"{type} {message}".ToLowerInvariant());
    }

    // Anthropic gives no code for these two 400s ("credit balance is too low" and a spend limit), only the message.
    private static bool NoCredit(string lower) =>
        lower.Contains("credit balance") || lower.Contains("api usage limits") || lower.Contains("insufficient_quota") || lower.Contains("billing");

    private static string? Cause(string lower, int? status)
    {
        if (lower.Contains("image") && lower.Contains("too many") || lower.Contains("more than 20 images") || lower.Contains("too many images"))
            return "O pedido tem imagens demais para o modelo. Envie menos imagens de uma vez.";
        if (lower.Contains("image") && (lower.Contains("exceed") || lower.Contains("too large") || lower.Contains("maximum") ||
            lower.Contains("dimension") || lower.Contains("pixel") || lower.Contains("px") || lower.Contains("size")))
            return "Uma imagem do pedido passou do limite do modelo. Corte ou reduza a imagem e anexe de novo.";
        if (status == 413 || lower.Contains("request_too_large") || lower.Contains("prompt is too long") ||
            lower.Contains("too many tokens") || lower.Contains("context length"))
            return "A conversa ou os anexos ficaram grandes demais para o modelo. Comece outra conversa ou envie menos arquivos.";
        if (NoCredit(lower))
            return "A conta do provedor do modelo está sem crédito. Recarregue a conta e tente de novo.";
        if (status is 401 or 403 || lower.Contains("authentication_error") || lower.Contains("permission_error") || lower.Contains("api key"))
            return "O provedor recusou a autenticação do modelo. Avise quem cuida da instalação.";
        if (lower.Contains("not_found_error") || lower.Contains("model") && (lower.Contains("not found") || lower.Contains("does not exist") || lower.Contains("not available")))
            return "O modelo escolhido não está disponível no provedor agora. Tente outro modelo.";
        return null;
    }

    private static (string? Type, string? Message) ReadErrorBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return (null, null);
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                return (Field(error, "type"), Field(error, "message"));
        }
        catch (JsonException) { }
        return (null, null);
    }

    private static string? Field(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Provider text may quote part of the request: drop data URIs, links and long tokens, then bound it.
    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var safe = Regex.Replace(text, @"data:[^\s""']+|https?://\S+|[A-Za-z0-9+/=_\-]{40,}", "…");
        safe = Regex.Replace(safe, @"\s+", " ").Trim();
        return safe.Length <= MaxTextLength ? safe : safe[..MaxTextLength] + "…";
    }
}
