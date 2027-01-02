// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using Aegis.Application.Chat;
using Aegis.Application.Llm;
using Aegis.Application.Prompts;
using Aegis.Application.Tools;
using Aegis.Domain.Entities;
using Aegis.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class ChatImageLimitTests
{
    // A PNG signature and IHDR size are enough for the size reader; the pixels are never decoded.
    private static string PngHeader(int width, int height)
    {
        var bytes = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)height);
        return Convert.ToBase64String(bytes);
    }

    [Fact]
    public void PictureOverTheSideLimitIsRefusedWithFileNameSizeAndLimit()
    {
        var error = Assert.Throws<ChatImageTooLargeException>(() =>
            ChatAttachmentContent.Prepare(Guid.NewGuid(), [new("captura.png", null, PngHeader(1080, 10837))]));
        Assert.Equal("captura.png tem 1080 × 10837 pixels. O limite é 8000 em cada lado. Corte a imagem em partes e anexe de novo.", error.Message);
    }

    [Fact]
    public void PictureAtTheSideLimitIsAccepted()
    {
        var content = ChatAttachmentContent.Prepare(Guid.NewGuid(), [new("limite.png", null, PngHeader(8000, 8000))]);
        Assert.Single(content.Files);
    }

    [Fact]
    public async Task StoredPictureOverTheLimitStaysOutOfLaterRequestsWithANote()
    {
        using var db = new AegisDbContext(new DbContextOptionsBuilder<AegisDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var conversation = new Conversation(Conversation.DefaultTitle);
        var original = conversation.AddMessage("user", "Segue a captura.");
        var image = ChatAttachmentContent.Prepare(original.Id, [new("captura.png", null, PngHeader(1, 1))]);
        image.Files[0].SetImageSize(1080, 10837);
        db.AddConversation(conversation);
        db.AddChatAttachments(image.Files);
        conversation.AddMessage("user", "Pode deixar.");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        const string question = "Veja a captura de tela que mandei.";
        var history = (await db.GetConversationWithMessagesAsync(conversation.Id))!.Messages;
        var files = await ChatAttachmentContent.ForFollowUpAsync(db, conversation.Id, history, question, default);
        var prompt = files.Apply(new PromptBuildResult("", null, [JsonSerializer.SerializeToElement(new { role = "user", content = question })]), question);
        var input = JsonSerializer.Serialize(prompt.InputItems, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.DoesNotContain("input_image", input);
        Assert.DoesNotContain(PngHeader(1, 1), input);
        Assert.Contains("não pôde ser aberta", input);
        Assert.Contains("8000 px", input);
    }
}
