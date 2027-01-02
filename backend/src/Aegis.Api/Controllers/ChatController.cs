// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Application.Chat;
using Aegis.Application.Common;
using Aegis.Application.Llm;
using Aegis.Application.Memory;
using Aegis.Application.Observability;
using Aegis.Application.Turns;
using Aegis.Application.Voice;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aegis.Api.Controllers;

[ApiController]
[Route("api/chat")]
public sealed class ChatController(IChatService chatService, IVoiceService voiceService, ILogger<ChatController> logger, IDetachedChatTurns? detachedTurns = null, IAnswerWork? answerWork = null) : ControllerBase
{
    private const string FriendlyFailureMessage = "Tive um problema para responder agora. Tenta de novo em alguns segundos.";

    private static readonly JsonSerializerOptions StreamJsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [HttpPost("messages")]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task<ActionResult<SendMessageResponse>> SendMessage(
        [FromBody] SendMessageRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || !request.HasMessage)
        {
            return BadRequest(new { error = "Message content cannot be empty." });
        }

        try
        {
            var response = await chatService.SendMessageAsync(request, cancellationToken);
            return response is null ? NoContent() : Ok(response);
        }
        catch (ArgumentException exception) when (exception.ParamName == nameof(SendMessageRequest.ReplaceMessageId))
        {
            return BadRequest(new { code = "invalid_message_edit", error = ChatMessageEdit.InvalidText });
        }
        catch (TurnAlreadyUsedException)
        {
            return Conflict(new { code = "turn_already_used", error = TurnAlreadyUsedException.TurnAlreadyUsedText });
        }
        catch (ChatImageTooLargeException exception)
        {
            return BadRequest(new { code = ChatUploadLimits.ImageTooLargeCode, error = exception.Message });
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
        catch (ConversationNotFoundException exception)
        {
            return NotFound(new { error = exception.Message });
        }
        catch (LlmRequestException exception)
        {
            logger.LogWarning(exception, "Chat model request failed.");
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "model_unavailable",
                error = exception.Message
            });
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unexpected chat request failure.");
            return StatusCode(StatusCodes.Status500InternalServerError, new { code = "chat_failed", error = FriendlyFailureMessage });
        }
    }

    [HttpPost("messages/stream")]
    [RequestSizeLimit(12 * 1024 * 1024)]
    public async Task StreamMessage(
        [FromBody] SendMessageRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || !request.HasMessage || request.TurnId is not { } turnId || turnId == Guid.Empty)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await Response.WriteAsJsonAsync(
                new { error = "Message content and a valid turnId are required." },
                cancellationToken);
            return;
        }

        try
        {
            HandsFreeReply.UserContent(request);
        }
        catch (ArgumentException exception)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await Response.WriteAsJsonAsync(new { error = exception.Message }, cancellationToken);
            return;
        }

        // Establish profiling in the consumer, outside the async iterator. Its
        // execution context then flows into every MoveNext, including after yield.
        var latencyDetail = Request.Headers["X-Aegis-Latency-Detail"] == "1";
        using var profile = TurnLatencyProfile.Begin(turnId, logger, capture: latencyDetail);
        Response.ContentType = "application/x-ndjson";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Append("X-Accel-Buffering", "no");

        try
        {
            // Typed turns outlive this connection; hands-free turns keep their direct stream.
            var events = request.IsHandsFree || detachedTurns is null
                ? chatService.StreamMessageAsync(request, cancellationToken).TrackAnswerWork(answerWork, turnId, Aegis.Application.Tools.ResearchTimeLimit.SafetyBound, AnswerWorkEnd.Spoken, cancellationToken)
                : RelayDetachedAsync(detachedTurns, request, cancellationToken);
            await foreach (var streamEvent in events)
            {
                await WriteStreamEventAsync(
                    latencyDetail && streamEvent.Type == "done" ? streamEvent with { Latency = TurnLatencyProfile.Snapshot() } : streamEvent,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The client disconnected; there is no stream left to notify.
        }
        catch (ConversationNotFoundException exception)
        {
            await WriteStreamErrorAsync(exception.Message, "conversation_not_found", StatusCodes.Status404NotFound, cancellationToken);
        }
        catch (ArgumentException exception) when (exception.ParamName == nameof(SendMessageRequest.ReplaceMessageId) && !Response.HasStarted)
        {
            await WriteStreamErrorAsync(ChatMessageEdit.InvalidText, "invalid_message_edit", StatusCodes.Status400BadRequest, cancellationToken);
        }
        catch (ArgumentException exception) when (exception.ParamName == nameof(SendMessageRequest.ReplyToMessageId) && !Response.HasStarted)
        {
            await WriteStreamErrorAsync(exception.Message, "invalid_message_reply", StatusCodes.Status400BadRequest, cancellationToken);
        }
        catch (ArgumentException exception) when (
            (request.InterruptedGeneration is not null || request.InterruptionReceipt.HasValue || request.ResearchJobId.HasValue) &&
            !Response.HasStarted)
        {
            // The receipt's session/conversation ownership can only be checked
            // while preparing the stream. A bad handoff is a client error, not
            // an unexpected server/model failure.
            await WriteStreamErrorAsync(exception.Message, "invalid_voice_generation_interruption", StatusCodes.Status400BadRequest, cancellationToken);
        }
        catch (LlmRequestException exception)
        {
            logger.LogWarning(exception, "Chat stream model request failed.");
            await WriteStreamErrorAsync(exception.Message, "model_unavailable", StatusCodes.Status502BadGateway, cancellationToken);
        }
        catch (ChatImageTooLargeException exception) when (!Response.HasStarted)
        {
            await WriteStreamErrorAsync(exception.Message, ChatUploadLimits.ImageTooLargeCode, StatusCodes.Status400BadRequest, cancellationToken);
        }
        catch (ArgumentException exception) when (request.HasAttachments && !Response.HasStarted)
        {
            await WriteStreamErrorAsync(exception.Message, "invalid_attachment", StatusCodes.Status400BadRequest, cancellationToken);
        }
        catch (TurnAlreadyUsedException) when (!Response.HasStarted)
        {
            await WriteStreamErrorAsync(TurnAlreadyUsedException.TurnAlreadyUsedText, "turn_already_used", StatusCodes.Status409Conflict, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unexpected chat stream failure.");
            await WriteStreamErrorAsync(FriendlyFailureMessage, "chat_failed", StatusCodes.Status500InternalServerError, cancellationToken);
        }
    }

    /// <summary>The server's own list of answers being produced; a phone reconciles its status notification with it.</summary>
    [HttpGet("answer-work")]
    public IActionResult AnswerWork() => Ok((answerWork?.Active() ?? []).Select(w => new { id = w.Id, conversationId = w.ConversationId, phase = w.Phase }));

    [HttpDelete("turns/{turnId:guid}")]
    public async Task<ActionResult<CancelTurnResult>> CancelTurn(
        Guid turnId,
        CancellationToken cancellationToken)
    {
        var result = await voiceService.CancelTurnAsync(turnId, "user_stop", cancellationToken);
        return Ok(result);
    }

    [HttpPost("turns/{turnId:guid}/complete")]
    public IActionResult CompleteTurnWithoutSpeech(Guid turnId)
    {
        return voiceService.TryCompleteTurnWithoutSpeech(turnId)
            ? NoContent()
            : Conflict();
    }

    [HttpGet("search")]
    public async Task<IActionResult> Search([FromServices] IConversationSearch search, [FromQuery] string? q = null, [FromQuery] int limit = 30,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "no-store";
        var terms = ConversationSearchText.Terms((q ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (terms.Count == 0) return Ok(new { hits = Array.Empty<object>(), more = false });
        try
        {
            var result = await search.SearchAsync(terms, all: true, limit, null, cancellationToken);
            return Ok(new { hits = result.Hits, more = result.More });
        }
        catch (ConversationSearchTimeoutException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "A busca demorou. Tente de novo." });
        }
    }

    [HttpGet("conversations/{conversationId:guid}")]
    public async Task<ActionResult<ConversationResponse>> GetConversation(
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        var conversation = await chatService.GetConversationAsync(conversationId, cancellationToken);
        if (conversation is null)
        {
            return NotFound(new { error = $"Conversation '{conversationId}' was not found." });
        }

        return Ok(detachedTurns is null ? conversation : conversation with { RunningTurnIds = detachedTurns.RunningTurnIds(conversationId) });
    }

    [HttpGet("conversations/primary")]
    public async Task<IActionResult> GetPrimaryConversation([FromServices] IPrimaryConversation primary,
        CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var conversationId = await primary.GetOrCreateAsync(cancellationToken);
        return Ok(new { conversationId });
    }

    [HttpGet("messages/{assistantMessageId:guid}/memory-activity")]
    public async Task<ActionResult<MemoryActivitySnapshot>> GetMemoryActivity(
        Guid assistantMessageId, CancellationToken cancellationToken)
    {
        var snapshot = await chatService.GetMemoryActivityAsync(assistantMessageId, cancellationToken);
        return snapshot is null ? NotFound() : Ok(snapshot);
    }

    [HttpGet("messages/{messageId:guid}/attachments/{attachmentId:guid}")]
    public async Task<IActionResult> GetAttachment(Guid messageId, Guid attachmentId,
        [FromServices] IAegisDbContext database, CancellationToken cancellationToken, [FromQuery] bool inline = false,
        [FromQuery] bool preview = false)
    {
        var file = await database.GetAttachmentAsync(messageId, attachmentId, cancellationToken);
        if (file is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        if (preview)
        {
            if (!AttachmentImagePreview.IsRaster(file.ContentType)) return StatusCode(StatusCodes.Status415UnsupportedMediaType);
            Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            if (AttachmentImagePreview.Cached(file.Id) is { } made) return File(made, AttachmentImagePreview.PreviewContentType);
            await using var source = await database.OpenAttachmentContentAsync(file, cancellationToken);
            if (file.Width is null)
            {
                // Older images get their size the first time a preview is asked for.
                if (await ImageSize.ReadAsync(source, file.SizeBytes, cancellationToken) is var (width, height))
                    await database.SetAttachmentImageSizeAsync(file.Id, width, height, cancellationToken);
                source.Position = 0;
            }
            var bytes = await AttachmentImagePreview.CreateAsync(source, file.SizeBytes, cancellationToken);
            if (bytes is null) { Response.Headers.CacheControl = "private, no-store"; return NotFound(); }
            AttachmentImagePreview.Remember(file.Id, bytes);
            return File(bytes, AttachmentImagePreview.PreviewContentType);
        }
        if (inline && AttachmentImagePreview.IsRaster(file.ContentType))
        {
            Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return File(await database.OpenAttachmentContentAsync(file, cancellationToken), file.ContentType);
        }
        Response.Headers.CacheControl = "private, no-store";
        var stream = await database.OpenAttachmentContentAsync(file, cancellationToken);
        if (inline)
        {
            try
            {
                var sample = new byte[Math.Min(64, file.SizeBytes)];
                await stream.ReadExactlyAsync(sample, cancellationToken);
                if (ChatAttachmentContent.IdentifyVideo(file.FileName, sample) is { } videoType)
                {
                    stream.Position = 0;
                    return File(stream, videoType, enableRangeProcessing: true);
                }
            }
            catch
            {
                await stream.DisposeAsync();
                throw;
            }
            await stream.DisposeAsync();
            return NotFound();
        }
        return File(stream, file.ContentType, file.FileName, enableRangeProcessing: true);
    }

    [HttpGet("conversations")]
    public async Task<ActionResult<ConversationPageResponse>> GetRecentConversations(
        [FromQuery] int limit = 30,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var conversations = await chatService.GetRecentConversationsAsync(limit, cursor, cancellationToken);
            return Ok(conversations);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    [HttpPatch("conversations/{conversationId:guid}/title")]
    public async Task<ActionResult<ConversationSummaryResponse>> RenameConversation(
        Guid conversationId,
        [FromBody] RenameConversationTitleRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new { error = "Title is required." });
        }

        try
        {
            var conversation = await chatService.RenameConversationAsync(
                conversationId,
                request.Title,
                cancellationToken);
            if (conversation is null)
            {
                return NotFound(new { error = $"Conversation '{conversationId}' was not found." });
            }

            return Ok(conversation);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    [HttpDelete("conversations/{conversationId:guid}")]
    public async Task<IActionResult> DeleteConversation(
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        // A running answer must not be saved into a conversation that is being deleted.
        if (detachedTurns is not null) await detachedTurns.CancelConversationAsync(conversationId, cancellationToken);
        var deleted = await chatService.DeleteConversationAsync(conversationId, cancellationToken);
        if (!deleted)
        {
            return NotFound(new { error = $"Conversation '{conversationId}' was not found." });
        }

        return NoContent();
    }

    private static async IAsyncEnumerable<ChatStreamEvent> RelayDetachedAsync(
        IDetachedChatTurns detachedTurns,
        SendMessageRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var turn = detachedTurns.Start(request);
        // Leaving this loop (a dropped connection) leaves the turn running on the server.
        var read = false;
        try
        {
            await foreach (var streamEvent in turn.Events.ReadAllAsync(cancellationToken))
            {
                yield return streamEvent;
            }
            read = true;
        }
        finally
        {
            if (!read) turn.Leave();
        }
        await turn.Completion;
    }

    private async Task WriteStreamEventAsync(object streamEvent, CancellationToken cancellationToken)
    {
        await Response.WriteAsync(
            JsonSerializer.Serialize(streamEvent, StreamJsonOptions) + "\n",
            cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }

    private async Task WriteStreamErrorAsync(
        string message,
        string code,
        int statusCode,
        CancellationToken cancellationToken)
    {
        if (!Response.HasStarted)
        {
            Response.StatusCode = statusCode;
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            await WriteStreamEventAsync(new { type = "error", code, message }, cancellationToken);
        }
    }
}
