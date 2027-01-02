// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.Api.Controllers;
using Aegis.Application.Voice;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class NodeEchoTestControllerTests
{
    private sealed class Speech(Func<Stream> audio) : IAegisSpeechClient
    {
        public List<SpeechRequest> Requests { get; } = [];
        public List<string> Cancelled { get; } = [];
        public Task<SpeechStreamResponse> StreamSpeechAsync(SpeechRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new SpeechStreamResponse(audio(), new("pcm_s16le", 24000, 1, "test")));
        }
        public Task CancelAsync(string nativeSpeechRequestId, CancellationToken cancellationToken = default) { Cancelled.Add(nativeSpeechRequestId); return Task.CompletedTask; }
        public Task<SpeechServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static NodeEchoTestController Controller(Speech speech) =>
        new(speech) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

    [Fact]
    public async Task EachFixedPartIsReadByHerVoiceAndNothingElseCanBeAsked()
    {
        var speech = new Speech(() => new MemoryStream([0, 1, 0, 2]));
        var controller = Controller(speech);
        foreach (var part in new[] { "alone", "phrases", "tv" })
        {
            var file = Assert.IsType<FileContentResult>(await controller.Reading(part, default));
            Assert.Equal(new byte[] { 0, 1, 0, 2 }, file.FileContents);
            Assert.Equal("24000", controller.Response.Headers["X-Aegis-Sample-Rate"]);
        }
        Assert.Equal(3, speech.Requests.Count);
        Assert.All(speech.Requests, request => Assert.Contains(request.Text, new[] { Aegis.Api.Nodes.EchoTestReading.Text("alone"), Aegis.Api.Nodes.EchoTestReading.Text("phrases"), Aegis.Api.Nodes.EchoTestReading.Text("tv") }));
        foreach (var other in new[] { "music", "ALONE", "../alone", "" })
            Assert.IsType<NotFoundObjectResult>(await controller.Reading(other, default));
        Assert.Equal(3, speech.Requests.Count);
    }

    [Fact]
    public async Task AVoiceThatFailsOrReturnsHalfASampleIsAnErrorAndIsCancelled()
    {
        var empty = new Speech(() => new MemoryStream([]));
        Assert.Equal(503, Assert.IsType<ObjectResult>(await Controller(empty).Reading("tv", default)).StatusCode);
        Assert.Single(empty.Cancelled);
        var odd = new Speech(() => new MemoryStream([1, 2, 3]));
        Assert.Equal(503, Assert.IsType<ObjectResult>(await Controller(odd).Reading("tv", default)).StatusCode);
        var huge = new Speech(() => new MemoryStream(new byte[(int)NodeEchoTestController.MaximumBytes + 2]));
        Assert.Equal(503, Assert.IsType<ObjectResult>(await Controller(huge).Reading("alone", default)).StatusCode);
    }

    [Fact]
    public void TheFixedTextsFitTheirTimeAtACalmPace()
    {
        // About 2.3 words per second: the texts must not read for less than the stretch they accompany.
        var words = (string part) => Aegis.Api.Nodes.EchoTestReading.Text(part)!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.InRange(words("alone"), 120, 180);
        Assert.InRange(words("phrases"), 55, 100);
        Assert.InRange(words("tv"), 30, 55);
    }
}
