// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using System.Text.Json;
using Aegis.Application.Chat;
using Aegis.Application.Llm;
using Aegis.Application.Models;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Models;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class AnthropicMessageTests
{
    private static readonly LlmRequestAuditData Audit = new("anthropic", "configured-model", true, 1, "{}", 200, null, null, null);

    [Fact]
    public void KeepsSignedBlocksForReplayAndDispatchesOnlyClientTools()
    {
        var message = JsonSerializer.SerializeToElement(new
        {
            id = "msg_1", model = "served-model", stop_reason = "tool_use",
            content = new object[]
            {
                new { type = "thinking", thinking = "hidden", signature = "opaque" },
                new { type = "server_tool_use", name = "web_search", id = "s1", input = new { query = "test" } },
                new { type = "web_search_tool_result", tool_use_id = "s1",
                    content = new[] { new { type = "web_search_result", url = "https://example.org/source", encrypted_content = "opaque" } } },
                new { type = "tool_use", id = "c1", name = "calendar_list", input = new { day = 5 } }
            }
        });

        var result = AnthropicMessage.Parse(message, Audit, null);
        Assert.Empty(result.Content);
        Assert.Equal("served-model", result.Model);
        Assert.Equal("msg_1", result.ResponseId);
        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("c1", call.Id);
        Assert.Equal(5, call.Arguments.GetProperty("day").GetInt32());
        var replay = Assert.Single(result.OutputItems, item => item.GetProperty("type").GetString() == "anthropic_message");
        Assert.Equal(message.GetProperty("content").GetRawText(), replay.GetProperty("content").GetRawText());
        Assert.DoesNotContain("opaque", result.MetadataJson!);
        var action = Assert.Single(result.OutputItems, item => item.GetProperty("type").GetString() == "web_search_call");
        Assert.Equal("completed", action.GetProperty("status").GetString());
    }

    [Fact]
    public void FailedWebFetchKeepsRequestedUrlForThePageReaderGate()
    {
        var response = JsonSerializer.SerializeToElement(new
        {
            id = "msg_fetch",
            content = new object[]
            {
                new { type = "server_tool_use", id = "f1", name = "web_fetch", input = new { url = "https://example.org/produto" } },
                new { type = "web_fetch_tool_result", tool_use_id = "f1", content = new { type = "web_fetch_tool_error", error_code = "unavailable" } },
                new { type = "server_tool_use", id = "f2", name = "web_fetch", input = new { url = "https://example.org/ok" } },
                new { type = "web_fetch_tool_result", tool_use_id = "f2", content = new { type = "web_fetch_result", url = "https://example.org/ok", content = new { title = "Ok" } } }
            }
        });

        var items = AnthropicMessage.Project(response).GetProperty("output").EnumerateArray().ToList();

        var failed = items.Single(item => item.GetProperty("id").GetString() == "f1");
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal("https://example.org/produto", failed.GetProperty("action").GetProperty("url").GetString());
        var completed = items.Single(item => item.GetProperty("id").GetString() == "f2");
        Assert.Equal("completed", completed.GetProperty("status").GetString());
        Assert.Equal("https://example.org/ok", completed.GetProperty("action").GetProperty("url").GetString());
    }

    [Fact]
    public void StreamsEvidenceAndCorrectlyOffsetsCitationsAcrossTextBlocks()
    {
        var stream = Start(new ModelToolRequest(new ModelRequest("", "Pesquisar"), [], NativeSearchActionBudget: 1));
        var chunks = new List<ModelToolStreamChunk>();
        void Send(object evt) => chunks.AddRange(stream.Accept(JsonSerializer.SerializeToElement(evt)));
        void Block(int index, object content_block)
        {
            Send(new { type = "content_block_start", index, content_block });
            Send(new { type = "content_block_stop", index });
        }

        const string url = "https://example.org/a";
        Send(new { type = "content_block_start", index = 0, content_block = new { type = "server_tool_use", id = "s1", name = "web_search", input = new { } } });
        Assert.Equal("in_progress", stream.WebObservation!.Value.GetProperty("output")[0].GetProperty("status").GetString());
        Send(new { type = "content_block_stop", index = 0 });
        Block(1, new { type = "web_search_tool_result", tool_use_id = "s1",
            content = new[] { new { type = "web_search_result", url, title = "Fonte", encrypted_content = "opaque" } } });
        Assert.Equal("https://example.org/a", Assert.Single(Assert.Single(chunks, c => c.WebResearchSources != null).WebResearchSources!).Url);
        Block(2, new { type = "text", text = "Veja " });
        Send(new { type = "content_block_start", index = 3, content_block = new { type = "text", text = "" } });
        Send(new { type = "content_block_delta", index = 3, delta = new { type = "text_delta", text = "aqui." } });
        Send(new { type = "content_block_delta", index = 3, delta = new { type = "citations_delta",
            citation = new { type = "web_search_result_location", url, title = "Fonte", encrypted_index = "index" } } });
        Send(new { type = "content_block_stop", index = 3 });
        Send(new { type = "message_delta", delta = new { stop_reason = "end_turn" }, usage = new { output_tokens = 12 } });
        Send(new { type = "message_stop" });

        Assert.Equal("Veja aqui.", string.Concat(chunks.Select(c => c.Content)));
        Assert.Equal(new[] { "started", "completed" }, chunks.Where(c => c.ToolStatus != null).Select(c => c.ToolStatus!.State));
        var completed = stream.Completed!.Value;
        Assert.Equal(12, completed.GetProperty("usage").GetProperty("output_tokens").GetInt32());
        Assert.Equal(10, completed.GetProperty("usage").GetProperty("input_tokens").GetInt32());
        var result = AnthropicMessage.Parse(completed, Audit, null);
        var evidence = WebResearchMetadata.Read(result.MetadataJson, result.Content)!;
        Assert.Equal(new WebResearchCitation(url, "Fonte", 5, 10), Assert.Single(evidence.Citations));
        Assert.True(Assert.Single(evidence.Sources).Cited);
    }

    [Fact]
    public void SeparatesTextAroundASearchAndKeepsCitedBlocksJoined()
    {
        var stream = Start(new ModelToolRequest(new ModelRequest("", "Pesquisar"), [], NativeSearchActionBudget: 1));
        var chunks = new List<ModelToolStreamChunk>();
        void Send(object evt) => chunks.AddRange(stream.Accept(JsonSerializer.SerializeToElement(evt)));
        void Block(int index, object content_block)
        {
            Send(new { type = "content_block_start", index, content_block });
            Send(new { type = "content_block_stop", index });
        }

        const string url = "https://example.org/a";
        Send(new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } });
        Send(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "Vou pesquisar isso " } });
        Send(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "para você." } });
        Send(new { type = "content_block_stop", index = 0 });
        Block(1, new { type = "server_tool_use", id = "s1", name = "web_search", input = new { } });
        Block(2, new { type = "web_search_tool_result", tool_use_id = "s1",
            content = new[] { new { type = "web_search_result", url, title = "Fonte", encrypted_content = "opaque" } } });
        Block(3, new { type = "text", text = "A capital é " });
        Send(new { type = "content_block_start", index = 4, content_block = new { type = "text", text = "" } });
        Send(new { type = "content_block_delta", index = 4, delta = new { type = "text_delta", text = "Brasília" } });
        Send(new { type = "content_block_delta", index = 4, delta = new { type = "citations_delta",
            citation = new { type = "web_search_result_location", url, title = "Fonte", encrypted_index = "index" } } });
        Send(new { type = "content_block_stop", index = 4 });
        // Citations split one sentence into consecutive blocks: these stay joined as sent.
        Block(5, new { type = "text", text = "." });
        Send(new { type = "message_delta", delta = new { stop_reason = "end_turn" }, usage = new { output_tokens = 12 } });
        Send(new { type = "message_stop" });

        const string uncited = "Vou pesquisar isso para você.\n\nA capital é ";
        Assert.Equal(uncited + "Brasília.", string.Concat(chunks.Select(c => c.Content)));
        var result = AnthropicMessage.Parse(stream.Completed!.Value, Audit, null);
        Assert.Equal(uncited + "Brasília.", result.Content);
        // The blocks sent back to Claude stay exactly as received.
        var replay = Assert.Single(result.OutputItems, item => item.GetProperty("type").GetString() == "anthropic_message");
        Assert.Equal("Vou pesquisar isso para você.", replay.GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal("A capital é ", replay.GetProperty("content")[3].GetProperty("text").GetString());
        var evidence = WebResearchMetadata.Read(result.MetadataJson, result.Content)!;
        Assert.Equal(new WebResearchCitation(url, "Fonte", uncited.Length, uncited.Length + "Brasília".Length),
            Assert.Single(evidence.Citations));
    }

    [Theory]
    [InlineData("Pronto. ", "Segue.", "Pronto. Segue.")]
    [InlineData("Pronto.", "\nSegue.", "Pronto.\nSegue.")]
    [InlineData("", "Segue.", "Segue.")]
    public void AddsNoSeparatorWhereWhitespaceOrNothingIsAlreadyThere(string before, string after, string expected)
    {
        var message = JsonSerializer.SerializeToElement(new
        {
            id = "m3", stop_reason = "end_turn",
            content = new object[]
            {
                new { type = "text", text = before },
                new { type = "thinking", thinking = "", signature = "opaque" },
                new { type = "text", text = after }
            }
        });

        Assert.Equal(expected, AnthropicMessage.Parse(message, Audit, null).Content);
    }

    [Fact]
    public void OnlyCompletedFetchesCountAsOpenedAndFailedSearchesRemainAuditable()
    {
        var message = JsonSerializer.SerializeToElement(new
        {
            id = "m2", stop_reason = "end_turn",
            content = new object[]
            {
                new { type = "web_search_tool_result", tool_use_id = "s1",
                    content = new { type = "web_search_tool_result_error", error_code = "unavailable" } },
                new { type = "server_tool_use", name = "web_fetch", id = "f1", input = new { url = "https://example.org/" } },
                new { type = "web_fetch_tool_result", tool_use_id = "f1",
                    content = new { type = "web_fetch_result", url = "https://example.org/article", content = new { title = "Article" } } },
                new { type = "text", text = "Resumo.", citations = new[] { new { type = "char_location", document_title = "Article", document_index = 0 } } }
            }
        });
        var response = AnthropicMessage.Parse(message, Audit, null);
        var actions = response.OutputItems.Where(item => item.GetProperty("type").GetString() == "web_search_call").ToList();
        Assert.Equal(2, actions.Count);
        Assert.Equal("failed", actions[0].GetProperty("status").GetString());
        Assert.Equal("open_page", actions[1].GetProperty("action").GetProperty("type").GetString());
        var evidence = WebResearchMetadata.Read(response.MetadataJson, response.Content)!;
        Assert.Equal("opened", Assert.Single(evidence.Sources).Kind);
        Assert.Equal("https://example.org/article", Assert.Single(evidence.Citations).Url);
    }

    [Fact]
    public void StreamsOnlyClosedSpeechSegmentsAndPreservesThinkingSignature()
    {
        var stream = Start(new ModelToolRequest(new ModelRequest("", "Oi"), [FinalSpeechSegments.Definition]));
        IEnumerable<ModelToolStreamChunk> Send(object evt) => stream.Accept(JsonSerializer.SerializeToElement(evt));
        Assert.Empty(Send(new { type = "content_block_start", index = 0, content_block = new { type = "thinking", thinking = "" } }));
        Assert.Empty(Send(new { type = "content_block_delta", index = 0, delta = new { type = "thinking_delta", thinking = "hidden" } }));
        Assert.Empty(Send(new { type = "content_block_delta", index = 0, delta = new { type = "signature_delta", signature = "signature" } }));
        Assert.Empty(Send(new { type = "content_block_stop", index = 0 }));
        Assert.Empty(Send(new { type = "content_block_start", index = 1,
            content_block = new { type = "tool_use", id = "c", name = FinalSpeechSegments.ToolName, input = new { } } }));
        IEnumerable<ModelToolStreamChunk> Input(string partial_json) =>
            Send(new { type = "content_block_delta", index = 1, delta = new { type = "input_json_delta", partial_json } });
        Assert.Empty(Input("{\"segments\":[\"Ol"));
        Assert.Equal("Olá.", Assert.Single(Input("á.\",\"Tu")).FinalSpeechSegment);
        Assert.Equal("Tudo bem?", Assert.Single(Input("do bem?\"],\"continuation\":\"continue\"}")).FinalSpeechSegment);
        Assert.Empty(Send(new { type = "content_block_stop", index = 1 }));
        Assert.Empty(Send(new { type = "message_delta", delta = new { stop_reason = "tool_use" } }));
        Assert.Empty(Send(new { type = "message_stop" }));
        var final = stream.Completed!.Value;
        Assert.Equal("signature", final.GetProperty("content")[0].GetProperty("signature").GetString());
        var response = AnthropicMessage.Parse(final, Audit, null);
        Assert.Equal(new[] { "Olá.", "Tudo bem?" }, FinalSpeechSegments.Read(response.ToolCalls, out var continuation));
        Assert.Equal("continue", continuation);
    }

    [Fact]
    public void RejectsTruncatedToolsMalformedFramesAndInStreamErrors()
    {
        var message = JsonSerializer.SerializeToElement(new { stop_reason = "max_tokens", content = new object[]
            { new { type = "tool_use", name = "calendar_create", id = "c", input = new { } } } });
        Assert.Throws<InvalidOperationException>(() => AnthropicMessage.Parse(message, Audit, null));
        var stream = Start(new ModelToolRequest(new ModelRequest("", ""), []));
        Assert.Throws<InvalidOperationException>(() => stream.Accept(JsonSerializer.SerializeToElement(new { type = "message_stop" })));
        var error = Assert.Throws<InvalidOperationException>(() =>
            stream.Accept(JsonSerializer.SerializeToElement(new { type = "error", error = new { message = "sensitive" } })));
        Assert.DoesNotContain("sensitive", error.Message);
        Assert.Null(stream.Completed);
    }

    // Every way of cutting the arguments into two deltas, with escapes and a non-ASCII letter at the edge.
    [Theory]
    [InlineData("{\"intent\":\"Vou ver \\\"isso\\\" em S\\u00e3o Paulo \u00e1.\",\"brief\":\"Pesquise tudo.\"}", "Vou ver \"isso\" em S\u00e3o Paulo \u00e1.")]
    [InlineData("{\"intent\":\"Oi \\n\\ud83d\\ude00 fim\",\"brief\":\"x\"}", "Oi \n\ud83d\ude00 fim")]
    public void ReleasesTheAnnouncementOnceWhenItClosesForEveryCutPosition(string json, string expected)
    {
        for (var cut = 0; cut <= json.Length; cut++)
        {
            var stream = Start(new ModelToolRequest(new ModelRequest("", "Oi"), [ResearchToolDefinition]));
            IEnumerable<ModelToolStreamChunk> Send(object evt) => stream.Accept(JsonSerializer.SerializeToElement(evt));
            Send(new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "c", name = "delegate_web_research", input = new { } } });
            var early = new List<string>();
            var closingQuote = json.IndexOf("\",\"brief\"", StringComparison.Ordinal);
            foreach (var part in new[] { json[..cut], json[cut..] })
            {
                if (part.Length == 0) continue;
                early.AddRange(Send(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = part } })
                    .Where(c => c.EarlyIntent is not null).Select(c => c.EarlyIntent!));
                // Out in the very delta that closes the string, not one delta later.
                if (part == json[..cut]) Assert.Equal(cut > closingQuote, early.Count == 1);
            }
            Assert.Equal([expected], early);
        }
    }

    [Theory]
    [InlineData("{\"brief\":\"Antes.\",\"intent\":\"Depois.\"}")]
    [InlineData("{\"intent\":\"Cortado")]
    [InlineData("{\"intent\":7,\"brief\":\"x\"}")]
    [InlineData("[\"intent\"]")]
    [InlineData("{\"intent\" \"sem dois pontos\"}")]
    public void ReleasesNothingWhenTheAnnouncementIsNotAClosedFirstString(string json)
    {
        var reader = new ResearchIntentReader();
        foreach (var character in json) Assert.Null(reader.Append(character.ToString()));
    }

    [Fact]
    public void AnnouncementComesOutBeforeTheBriefDeltasAndOnlyOnce()
    {
        var stream = Start(new ModelToolRequest(new ModelRequest("", "Oi"), [ResearchToolDefinition]));
        IEnumerable<ModelToolStreamChunk> Send(object evt) => stream.Accept(JsonSerializer.SerializeToElement(evt));
        Send(new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "c", name = "delegate_web_research", input = new { } } });
        IEnumerable<ModelToolStreamChunk> Input(string partial_json) =>
            Send(new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json } });
        Assert.Empty(Input("{\"intent\":\"Vou pes"));
        Assert.Equal("Vou pesquisar.", Assert.Single(Input("quisar.\",\"bri")).EarlyIntent);
        Assert.Empty(Input("ef\":\"Um texto longo"));
        Assert.Empty(Input(" que continua.\"}"));
    }

    private static readonly ModelToolDefinition ResearchToolDefinition = new("delegate_web_research", "d",
        JsonSerializer.SerializeToElement(new { type = "object", properties = new { intent = new { type = "string" }, brief = new { type = "string" } } }));

    private static AnthropicStream Start(ModelToolRequest request)
    {
        var stream = new AnthropicStream(request);
        Assert.Empty(stream.Accept(JsonSerializer.SerializeToElement(new
        {
            type = "message_start",
            message = new { id = "m", model = "served-model", content = Array.Empty<object>(), usage = new { input_tokens = 10 } }
        })));
        return stream;
    }
}
