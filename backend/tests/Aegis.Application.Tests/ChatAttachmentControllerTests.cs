// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Aegis.Api.Controllers;
using Aegis.Application.Chat;
using Aegis.Application.Common;
using Aegis.Application.Voice;
using Aegis.Domain.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aegis.Application.Tests;

// The attachment and message routes called as the web host calls them, over the in-memory database.
public sealed class ChatAttachmentControllerTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static ChatController Controller(ChatEditHarness h, MemoryStream? body = null)
    {
        var context = new DefaultHttpContext();
        if (body is not null) context.Response.Body = body;
        return new ChatController(h.Chat, null!, NullLogger<ChatController>.Instance)
            { ControllerContext = new() { HttpContext = context } };
    }

    private static async Task<(Guid Message, Guid File)> SeedFileAsync(ChatEditHarness h, string name, string type, byte[] data)
    {
        var (_, messages) = await h.SeedAsync(("user", "com arquivo"));
        var file = new ChatAttachment(messages[0].Id, 0, name, type, data);
        h.Db.ChatAttachments.Add(file);
        await h.Db.SaveChangesAsync();
        return (messages[0].Id, file.Id);
    }

    private static string Json(object? value) => JsonSerializer.Serialize(value);

    [Fact]
    public async Task PreviewOfANonRasterTypeIs415AndNeverServed()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        foreach (var (name, type) in new[] { ("a.svg", "image/svg+xml"), ("a.html", "text/html"), ("a.txt", "text/plain"), ("a.pdf", "application/pdf") })
        {
            var (message, file) = await SeedFileAsync(h, name, type, "<svg onload=alert(1)/>"u8.ToArray());
            var result = await Controller(h).GetAttachment(message, file, h.Db, default, preview: true);
            Assert.Equal(415, Assert.IsAssignableFrom<StatusCodeResult>(result).StatusCode);
        }
    }

    // The app builds these exact query strings. ASP.NET binds a bool only from true/false, so "1" would be refused with 400.
    [Theory]
    [InlineData("?preview=true", 404)]
    [InlineData("?inline=true", 200)]
    [InlineData("?preview=1", 400)]
    [InlineData("?inline=1", 400)]
    public async Task TheQueryStringsTheAppSendsAreAcceptedByTheRoute(string query, int expected)
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var broken = Png.AsSpan(0, 8).ToArray().Concat("lixo"u8.ToArray()).ToArray();
        var (message, file) = await SeedFileAsync(h, "foto.png", "image/png", expected == 404 ? broken : Png);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(ChatController).Assembly);
        builder.Services.AddSingleton<IChatService>(h.Chat);
        builder.Services.AddSingleton(DispatchProxy.Create<IVoiceService, HandsFreeVoiceTests.Proxy>());
        builder.Services.AddSingleton<IAegisDbContext>(h.Db);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        using var response = await app.GetTestClient().GetAsync($"/api/chat/messages/{message}/attachments/{file}{query}");
        Assert.Equal((HttpStatusCode)expected, response.StatusCode);
    }

    [Fact]
    public async Task PreviewOfAnUnknownAttachmentIs404()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (message, _) = await SeedFileAsync(h, "a.png", "image/png", Png);
        Assert.IsType<NotFoundResult>(await Controller(h).GetAttachment(message, Guid.NewGuid(), h.Db, default, preview: true));
    }

    [Fact]
    public async Task PreviewThatCannotBeMadeIs404AndOldImagesGetTheirSizeOnTheFirstTry()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var broken = Png.AsSpan(0, 8).ToArray().Concat("lixo"u8.ToArray()).ToArray();
        var (message, file) = await SeedFileAsync(h, "velha.png", "image/png", broken);
        Assert.IsType<NotFoundResult>(await Controller(h).GetAttachment(message, file, h.Db, default, preview: true));
        Assert.Null((await h.Db.ChatAttachments.SingleAsync()).Width);

        var (message2, file2) = await SeedFileAsync(h, "velha2.png", "image/png", Png);
        await Controller(h).GetAttachment(message2, file2, h.Db, default, preview: true);
        var stored = await h.Db.ChatAttachments.SingleAsync(a => a.Id == file2);
        Assert.Equal((1, 1), (stored.Width, stored.Height));
    }

    [Fact]
    public async Task PreviewThatRunsOutOfTimeGivesNoPreviewInsteadOfFailing()
    {
        using var stuck = new CancellationTokenSource();
        var result = await AttachmentImagePreview.CreateAsync(new NeverEndingStream(), 10, stuck.Token, TimeSpan.FromMilliseconds(50));
        Assert.Null(result);
    }

    private sealed class NeverEndingStream : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [AttachmentVideoMediaTests.FfmpegFact]
    public async Task PreviewIs200WebpWithPrivateImmutableCache()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (message, file) = await SeedFileAsync(h, "foto.png", "image/png", Png);
        var controller = Controller(h);
        var result = await controller.GetAttachment(message, file, h.Db, default, preview: true);
        var content = Assert.IsType<FileContentResult>(result);
        Assert.Equal("image/webp", content.ContentType);
        Assert.Equal("WEBP"u8.ToArray(), content.FileContents[8..12]);
        Assert.Equal("private, max-age=31536000, immutable", controller.Response.Headers.CacheControl);
        Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions);
    }

    [Fact]
    public async Task APreviewAlreadyMadeIsServedWithoutMakingItAgain()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (message, file) = await SeedFileAsync(h, "foto.png", "image/png", Png);
        // Not a decodable picture: only the cache can have produced these bytes.
        byte[] made = [1, 2, 3];
        AttachmentImagePreview.Remember(file, made);
        var controller = Controller(h);
        var content = Assert.IsType<FileContentResult>(await controller.GetAttachment(message, file, h.Db, default, preview: true));
        Assert.Same(made, content.FileContents);
        Assert.Equal("image/webp", content.ContentType);
        Assert.Equal("private, max-age=31536000, immutable", controller.Response.Headers.CacheControl);
    }

    [Fact]
    public async Task NewImageUploadGetsItsSizeAndTheIndexSendsIt()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "foto"));
        var image = new UploadedChatFile("foto.png", "image/png", Png.Length, DateTimeOffset.UtcNow.AddHours(1));
        var note = new UploadedChatFile("nota.txt", "text/plain", 2, DateTimeOffset.UtcNow.AddHours(1));
        h.Db.ChatUploads.AddRange(image, note);
        h.Db.ChatUploadChunks.AddRange(new ChatUploadChunk(image.Id, 0, Png), new ChatUploadChunk(note.Id, 0, "ok"u8.ToArray()));
        await h.Db.SaveChangesAsync();

        h.Db.AddChatAttachments(await h.Db.ResolveChatUploadsAsync(messages[0].Id, [image.Id, note.Id], default));
        await h.Db.SaveChangesAsync();

        var sent = (await h.Db.GetAttachmentIndexAsync(conversationId, default))[messages[0].Id].ToArray();
        Assert.Equal((1, 1), (sent[0].Width, sent[0].Height));
        Assert.Null(sent[1].Width);
        Assert.Contains("\"width\":1,\"height\":1", JsonSerializer.Serialize(sent[0], new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public async Task InlineServesOnlyRasterWithItsRealTypeAndNosniff()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (message, file) = await SeedFileAsync(h, "foto.png", "image/png", Png);
        var controller = Controller(h);
        var served = Assert.IsType<FileStreamResult>(await controller.GetAttachment(message, file, h.Db, default, inline: true));
        Assert.Equal("image/png", served.ContentType);
        Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions);
        Assert.StartsWith("private", controller.Response.Headers.CacheControl.ToString());

        foreach (var (name, type) in new[] { ("a.svg", "image/svg+xml"), ("a.html", "text/html"), ("a.txt", "text/plain") })
        {
            var (otherMessage, other) = await SeedFileAsync(h, name, type, Encoding.UTF8.GetBytes("<script>alert(1)</script>"));
            Assert.IsType<NotFoundResult>(await Controller(h).GetAttachment(otherMessage, other, h.Db, default, inline: true));
        }
    }

    [Fact]
    public async Task DownloadGivesTheOriginalBytesWithItsNameAndRangesAndOnlyThroughTheMessageThatOwnsIt()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var csv = "total\n42"u8.ToArray();
        var (message, file) = await SeedFileAsync(h, "relatório.csv", "text/csv", csv);
        var controller = Controller(h);
        var served = Assert.IsType<FileStreamResult>(await controller.GetAttachment(message, file, h.Db, default));
        Assert.Equal("text/csv", served.ContentType);
        Assert.Equal("relatório.csv", served.FileDownloadName);
        Assert.True(served.EnableRangeProcessing);
        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
        using var copy = new MemoryStream();
        await served.FileStream.CopyToAsync(copy);
        Assert.Equal(csv, copy.ToArray());

        // Another message does not own the file.
        var (other, _) = await SeedFileAsync(h, "outro.csv", "text/csv", csv);
        Assert.IsType<NotFoundResult>(await Controller(h).GetAttachment(other, file, h.Db, default));
    }

    [Fact]
    public async Task EditRefusedAndReusedTurnAnswer400And409ThroughTheController()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "U1"), ("assistant", "A1"), ("user", "U2"));

        var invalid = Assert.IsType<BadRequestObjectResult>(
            (await Controller(h).SendMessage(h.Edit(conversationId, messages[1].Id, "X"), default)).Result);
        Assert.Contains("\"invalid_message_edit\"", Json(invalid.Value));

        var reused = h.Edit(conversationId, messages[2].Id, "NOVA");
        h.Registry.Register(reused.TurnId!.Value, Guid.NewGuid());
        var conflict = Assert.IsType<ConflictObjectResult>((await Controller(h).SendMessage(reused, default)).Result);
        Assert.Contains("\"turn_already_used\"", Json(conflict.Value));
        Assert.Equal(3, (await h.VisibleAsync(conversationId)).Count);
    }

    [Fact]
    public async Task StreamedEditRefusedAndReusedTurnAnswer400And409()
    {
        await using var h = await ChatEditHarness.CreateAsync();
        var (conversationId, messages) = await h.SeedAsync(("user", "U1"), ("assistant", "A1"), ("user", "U2"));

        var refusedBody = new MemoryStream();
        var refused = Controller(h, refusedBody);
        await refused.StreamMessage(h.Edit(conversationId, messages[1].Id, "X"), default);
        Assert.Equal(400, refused.Response.StatusCode);
        Assert.Contains("invalid_message_edit", Encoding.UTF8.GetString(refusedBody.ToArray()));

        var reused = h.Edit(conversationId, messages[2].Id, "NOVA");
        h.Registry.Register(reused.TurnId!.Value, Guid.NewGuid());
        var conflictBody = new MemoryStream();
        var conflict = Controller(h, conflictBody);
        await conflict.StreamMessage(reused, default);
        Assert.Equal(409, conflict.Response.StatusCode);
        Assert.Contains("turn_already_used", Encoding.UTF8.GetString(conflictBody.ToArray()));
    }
}
