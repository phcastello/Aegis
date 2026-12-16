using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aegis.Application.Chat;
using Aegis.Application.Models;
using Aegis.Application.Tools;
using Aegis.Application.Voice;
using Aegis.Infrastructure.Models;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class AnthropicPayloadTests
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private static JsonElement Payload(ModelToolRequest request) =>
        Json(AnthropicPayload.Create(request, new AnthropicOptions(), stream: true));

    [Fact]
    public void ToolSchemaLosesOnlyItsTopLevelUnion()
    {
        var schema = Json(new
        {
            type = "object",
            properties = new
            {
                eventId = new { type = "string" },
                when = new { anyOf = new object[] { new { type = "string" }, new { type = "null" } } },
                events = new { type = "array", items = new { type = "object" } }
            },
            oneOf = new object[] { new { required = new[] { "events" } }, new { required = new[] { "eventId" } } },
            additionalProperties = false
        });
        var request = new ModelToolRequest(new ModelRequest("identity", "question"),
            [new ModelToolDefinition("calendar_update_event", "Altera um evento.", schema)]);

        var sent = Payload(request).GetProperty("tools")[0].GetProperty("input_schema");

        Assert.False(sent.TryGetProperty("oneOf", out _));
        Assert.Equal("object", sent.GetProperty("type").GetString());
        Assert.False(sent.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(3, sent.GetProperty("properties").EnumerateObject().Count());
        Assert.Equal(2, sent.GetProperty("properties").GetProperty("when").GetProperty("anyOf").GetArrayLength());
    }

    [Fact]
    public void KeepsTrustedPolicySeparateFromUserDataAndConvertsInlineAttachments()
    {
        var request = new ModelToolRequest(new ModelRequest("identity", "question", InputItems:
        [
            Json(new { role = "developer", content = new[] { new { type = "input_text", text = "identity" } } }),
            Json(new { role = "user", content = "history" }),
            Json(new { role = "assistant", content = "answer" }),
            Json(new { role = "user", content = new object[]
            {
                new { type = "input_image", image_url = "data:image/jpeg;base64,YWJj" },
                new { type = "input_file", file_data = "data:application/pdf;base64,ZGVm" },
                new { type = "input_text", text = "question" }
            }}),
            Json(new { role = "user", content = "private memory" }),
            Json(new { role = "developer", content = "runtime" })
        ]), []);
        var body = Payload(request);
        var system = body.GetProperty("system");
        Assert.Equal(2, system.GetArrayLength());
        Assert.Equal("identity", system[0].GetProperty("text").GetString());
        Assert.Equal("ephemeral", system[0].GetProperty("cache_control").GetProperty("type").GetString());
        Assert.Equal("runtime", system[1].GetProperty("text").GetString());
        var messages = body.GetProperty("messages");
        Assert.Equal(new[] { "user", "assistant", "user", "user" },
            messages.EnumerateArray().Select(m => m.GetProperty("role").GetString()));
        Assert.Equal("private memory", messages[3].GetProperty("content").GetString());
        var parts = messages[2].GetProperty("content");
        Assert.Equal("image", parts[0].GetProperty("type").GetString());
        Assert.Equal("YWJj", parts[0].GetProperty("source").GetProperty("data").GetString());
        Assert.Equal("document", parts[1].GetProperty("type").GetString());
        Assert.Equal("application/pdf", parts[1].GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal("question", parts[2].GetProperty("text").GetString());
        Assert.False(body.TryGetProperty("tools", out _));
        Assert.False(body.TryGetProperty("tool_choice", out _));
    }

    [Fact]
    public void ToolReceiptStaysInMessagesAtItsPositionNotInTheSystemPrompt()
    {
        var receipt = ToolReceipts.Prefix + " neste pedido foram executadas reminder_create (sucesso).";
        var request = new ModelToolRequest(new ModelRequest("", "question", InputItems:
        [
            Json(new { role = "developer", content = "identity" }),
            Json(new { role = "user", content = "A" }),
            Json(new { role = "developer", content = receipt }),
            Json(new { role = "assistant", content = "B" }),
            Json(new { role = "user", content = "C" }),
            Json(new { role = "developer", content = "runtime" })
        ]), []);
        var body = Payload(request);
        var system = body.GetProperty("system").EnumerateArray().Select(block => block.GetProperty("text").GetString());
        Assert.Equal(new[] { "identity", "runtime" }, system);
        var messages = body.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "user", "user", "assistant", "user" }, messages.Select(m => m.GetProperty("role").GetString()));
        Assert.Equal(new[] { "A", receipt, "B", "C" }, messages.Select(m => m.GetProperty("content").GetString()));
    }

    [Fact]
    public void ToolReceiptInAnUnansweredTurnStaysBetweenItsRequestAndTheNextOne()
    {
        var receipt = ToolReceipts.Prefix + " neste pedido foram executadas reminder_create (sucesso).";
        var request = new ModelToolRequest(new ModelRequest("", "question", InputItems:
        [
            Json(new { role = "developer", content = "identity" }),
            Json(new { role = "user", content = "A" }),
            Json(new { role = "developer", content = receipt }),
            Json(new { role = "user", content = "C" })
        ]), []);
        var body = Payload(request);
        Assert.DoesNotContain(receipt, body.GetProperty("system").GetRawText());
        Assert.Equal(new[] { "A", receipt, "C" },
            body.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()));
    }

    [Fact]
    public async Task OfficeContentRemainsReadableThroughTheLocalReaderWithoutUploadingItsBinary()
    {
        using var office = new MemoryStream();
        using (var package = new ZipArchive(office, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var document = package.CreateEntry("word/document.xml").Open();
            document.Write("<document><p><t>teste de leitura</t></p></document>"u8);
        }
        var attachments = ChatAttachmentContent.Prepare(Guid.NewGuid(),
            [new("ata.docx", null, Convert.ToBase64String(office.ToArray()))]);
        var reader = new AttachmentReadTool();
        var body = Payload(new(new ModelRequest("", "ata", InputItems: [attachments.UserInput("ata")]),
            [new(reader.Name, reader.Description, reader.ParametersSchema)]));
        var content = body.GetProperty("messages")[0].GetProperty("content");
        Assert.Contains("ata.docx", content.GetRawText());
        Assert.Contains(reader.Name, content.GetRawText());
        Assert.DoesNotContain("base64", content.GetRawText());
        var context = new ToolExecutionContext(Guid.NewGuid(), Guid.NewGuid(), "", AttachmentReader: attachments);
        var result = await reader.ExecuteAsync(Json(new { action = "read", id = 1 }), context);
        Assert.Contains("teste de leitura", result.Content);
    }

    [Fact]
    public void RejectsExternalImageUrlsInAttachments()
    {
        var input = Json(new { role = "user", content = new[]
            { new { type = "input_image", image_url = "https://example.org/photo.jpg" } } });
        var request = new ModelToolRequest(new ModelRequest("", "", InputItems: [input]), []);
        Assert.Throws<InvalidOperationException>(() => Payload(request));
    }

    [Fact]
    public void PreservesThinkingOnlyForConsecutiveCallsWithUnchangedPolicyAndTools()
    {
        var request = new ModelToolRequest(new("policy", "question"),
            [new("echo", "Echo", Json(new { type = "object" }))]);
        var policy = AnthropicPayload.Prefix(JsonNode.Parse(Payload(request).GetRawText())!.AsObject());
        JsonElement Call(string id, string prefix) => Json(new { type = "anthropic_message", role = "assistant",
            prefix, content = new object[]
            {
                new { type = "thinking", thinking = "", signature = id },
                new { type = "tool_use", name = "echo", id, input = new { } }
            } });
        JsonElement Result(string id) => Json(new { type = "function_call_output", call_id = id, output = "ok" });
        var next = request with { InputItems = [
            Json(new { role = "user", content = "question" }),
            Call("a", policy), Result("a"), Call("b", "other"), Result("b"), Call("c", policy), Result("c")
        ] };
        var messages = Payload(next).GetProperty("messages");
        Assert.Single(messages[1].GetProperty("content").EnumerateArray());
        Assert.Single(messages[3].GetProperty("content").EnumerateArray());
        Assert.Equal("c", messages[5].GetProperty("content")[0].GetProperty("signature").GetString());
        Assert.DoesNotContain("signature", Payload(next with { Tools = [] }).GetRawText());
        Assert.DoesNotContain("signature", Payload(next with { Request = new("new policy", "question") }).GetRawText());
    }

    [Fact]
    public void KeepsEvidenceAndToolResultsButDropsInvalidThinkingAfterAChangeOfTools()
    {
        object[] signed =
        [
            new { type = "thinking", thinking = "private", signature = "signature" },
            new { type = "redacted_thinking", data = "redacted" },
            new { type = "server_tool_use", id = "search", name = "web_search", input = new { query = "test" } },
            new { type = "web_search_tool_result", tool_use_id = "search",
                content = new[] { new { type = "web_search_result", encrypted_content = "opaque" } } },
            new { type = "tool_use", name = "first", id = "a", input = new { } },
            new { type = "tool_use", name = "second", id = "b", input = new { } }
        ];
        var request = new ModelToolRequest(new ModelRequest("policy", "question"), [], InputItems:
        [
            Json(new { role = "user", content = "question" }),
            Json(new { type = "anthropic_message", role = "assistant", prefix = "previous", content = signed }),
            Json(new { type = "message", role = "assistant", content = "projection" }),
            Json(new { type = "function_call", call_id = "a", name = "first" }),
            Json(new { type = "web_search_call", id = "search" }),
            Json(new { type = "function_call_output", call_id = "a", output = "private result" }),
            Json(new { type = "function_call_output", call_id = "b", output = new object[]
            {
                new { type = "input_text", text = "frame" },
                new { type = "input_image", image_url = "data:image/png;base64,YWJj" }
            }}),
            Json(new { type = "anthropic_message", role = "assistant",
                content = new[] { new { type = "tool_use", name = "third", id = "c", input = new { } } } }),
            Json(new { type = "message", role = "assistant", content = "projection" }),
            Json(new { type = "function_call_output", call_id = "c", output = "third result" }),
            Json(new { role = "developer", content = "policy" })
        ], NativeSearchActionBudget: 19);
        var body = Payload(request);
        var messages = body.GetProperty("messages");
        Assert.Equal(5, messages.GetArrayLength());
        Assert.Equal(Json(signed[2..]).GetRawText(), messages[1].GetProperty("content").GetRawText());
        Assert.Equal(Json(signed).GetRawText(), request.InputItems![1].GetProperty("content").GetRawText());
        var outputs = messages[2].GetProperty("content");
        Assert.Equal(2, outputs.GetArrayLength());
        Assert.Equal("tool_result", outputs[0].GetProperty("type").GetString());
        Assert.Equal("a", outputs[0].GetProperty("tool_use_id").GetString());
        Assert.Equal("image", outputs[1].GetProperty("content")[1].GetProperty("type").GetString());
        Assert.Equal("c", messages[4].GetProperty("content")[0].GetProperty("tool_use_id").GetString());
        var search = body.GetProperty("tools")[0];
        Assert.Equal("web_search", search.GetProperty("name").GetString());
        Assert.Equal("direct", search.GetProperty("allowed_callers")[0].GetString());
        Assert.Equal(20, search.GetProperty("max_uses").GetInt32());
        var audit = Json(AnthropicPayload.Create(request, new AnthropicOptions(), stream: true, audit: true)).GetRawText();
        Assert.DoesNotContain("private", audit);
        Assert.DoesNotContain("opaque", audit);
        Assert.DoesNotContain("YWJj", audit);
    }

    [Fact]
    public void PendingVoiceDecisionSuppressesWebAndPreservesStrictTerminalSpeech()
    {
        var body = Payload(new(new ModelRequest("policy", ""),
            [FinalSpeechSegments.Definition, HandsFreeDirection.IgnoreDefinition], NativeSearchActionBudget: 20));
        Assert.True(body.GetProperty("tool_choice").GetProperty("disable_parallel_tool_use").GetBoolean());
        var tools = body.GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        Assert.All(tools.EnumerateArray(), t => Assert.True(t.GetProperty("strict").GetBoolean()));
        var terminal = tools[1];
        Assert.Equal(FinalSpeechSegments.ToolName, terminal.GetProperty("name").GetString());
        Assert.True(terminal.GetProperty("eager_input_streaming").GetBoolean());
        Assert.DoesNotContain("maxItems", terminal.GetProperty("input_schema").GetRawText());
        Assert.Contains("maxItems", FinalSpeechSegments.Definition.ParametersSchema.GetRawText());
    }

    [Fact]
    public void ExhaustingSearchBudgetStillAllowsCitedFetch()
    {
        var body = Payload(new(new ModelRequest("policy", "question"), [], NativeSearchActionBudget: 0));
        var fetch = Assert.Single(body.GetProperty("tools").EnumerateArray());
        Assert.Equal("web_fetch", fetch.GetProperty("name").GetString());
        Assert.True(fetch.GetProperty("citations").GetProperty("enabled").GetBoolean());
        Assert.Equal("none", fetch.GetProperty("url_sources").GetProperty("client_tool_results").GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("claude-sonnet-5-5", "low", "between_tools")]
    [InlineData("claude-haiku-5-5", "low", "disabled")]
    [InlineData("claude-sonnet-5-5", "max", null)]
    [InlineData("claude-opus-5-5", "high", null)]
    public void OnlyUsesThinkingControlsSupportedByTheModel(string model, string effort, string? expected)
    {
        var options = new AnthropicOptions { ChatModel = model, ChatReasoningEffort = effort };
        var body = Json(AnthropicPayload.Create(new(new ModelRequest("", "question"), []), options, stream: false));
        Assert.Equal(effort, body.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal(expected, body.TryGetProperty("thinking", out var thinking) ? thinking.GetProperty("type").GetString() : null);
    }
}
