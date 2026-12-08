using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ToolStreamingTests
{
    public static IEnumerable<object[]> ValidCases()
    {
        foreach (string profile in new[] { "generic-json", "qwen-json", "qwen-xml", "llama3-json", "gpt-oss-harmony" })
        {
            yield return [profile, "", Call(profile, "café 😀 \"quoted\" \\ path\nnext"), false];
            yield return [profile, "", Answer(profile, "café 😀 \"quoted\" \\ path\nnext"), false];
            yield return [profile, "", Answer(profile, ""), false];
            if (profile is "qwen-json" or "qwen-xml")
            {
                yield return [profile, "", "\r\n<think>\r\nreason 😀 \r\n</think>\nanswer \n" + Call(profile) + "\n" + Call(profile, "Paris") + "<|im_end|>", false];
                yield return [profile, "<|im_start|>assistant\n<think>\n", "reason</think>\n" + Call(profile) + "<|im_end|>", false];
                yield return [profile, "<|im_start|>assistant\n<tool_call>\n", Call(profile)[12..] + "<|im_end|>", true];
                yield return [profile, "", "<think>\n \n</think>\n answer\t \r\n<|im_end|>", false];
                yield return [profile, "", "<think>\nreason\n", false]; // A text-only output limit can end during reasoning.
                yield return [profile, "", "answer\r\n", false];
            }

            if (profile == "qwen-json")
            {
                yield return [profile, "", Call(profile, "quoted </tool_call> <tool_call> </think>"), false];
            }

            if (profile == "llama3-json")
            {
                yield return [profile, "", "<|python_tag|>" + Call(profile) + "<|eom_id|>", false];
                yield return [profile, "", "<think>reason 😀</think>\n" + Call(profile) + "<|eom_id|>", false];
                yield return [profile, "<|start_header_id|>assistant<|end_header_id|>\n\n", Call(profile) + "<|eot_id|>", true];
                yield return [profile, "", "{\"answer\":\"café 😀\"}<|eot_id|>", false];
                yield return [profile, "", "answer\t \r\n<|eot_id|>", false];
            }

            if (profile == "gpt-oss-harmony")
            {
                const string thought = "<|start|>assistant<|channel|>analysis<|message|>reason 😀 \n<|end|>";
                yield return [profile, "<|start|>assistant", thought + Call(profile), false];
                yield return [profile, "<|start|>assistant<|channel|>analysis<|message|>", "reason 😀<|end|>" + Answer(profile), false];
                yield return [profile, "<|start|>assistant to=functions.", Call(profile)["<|start|>assistant to=functions.".Length..], true];
                yield return
                [
                    profile, "<|start|>assistant", (thought + Answer(profile)).Replace("<|start|>", "<|im_start|>")
                    .Replace("<|channel|>", "<|meta_sep|>").Replace("<|message|>", "<|im_sep|>")
                    .Replace("<|end|>", "<|im_end|>").Replace("<|return|>", "<|fim_suffix|>"),
                    false
                ];
                yield return [profile, "", thought + "<|start|>assistant<|channel|>commentary<|message|>comment\n<|end|>" + Answer(profile), false];
                yield return [profile, "", "<|start|>assistant<|channel|>final<|message|>answer \n", false];
            }
        }

        yield return ["generic-json", "", """{"kind":"tool_calls","calls":[{"name":"weather","arguments":{"city":"Seattle"}},{"name":"weather","arguments":{"city":"Paris"}}]}""", false];
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        foreach (string profile in new[] { "generic-json", "qwen-json", "qwen-xml", "llama3-json", "gpt-oss-harmony" })
        {
            yield return [profile, Call(profile)[..^2]];
            yield return [profile, Call(profile).Replace("weather", "ghost", StringComparison.Ordinal)];
        }

        yield return ["generic-json", """{"kind":"tool_calls","calls":[{"name":"weather","arguments":{"city":"Seattle"}},{"name":"weather","arguments":{"city":42}}]}"""];
        yield return ["qwen-json", "<think>reason</think>answer\n" + Call("qwen-json") + "\n" + NativeFunctionTests.Call("qwen-json", "{\"city\":42}")];
        yield return ["qwen-xml", "<think>reason</think>" + Call("qwen-xml") + "\n" + Call("qwen-xml").Replace("city", "unknown", StringComparison.Ordinal)];
        yield return ["qwen-json", "<think>reason" + Call("qwen-json")];
        yield return ["qwen-json", "answer<|im_end|>unexpected"];
        yield return ["llama3-json", "answer<|eot_id|>unexpected"];
        yield return ["gpt-oss-harmony", Answer("gpt-oss-harmony") + "unexpected"];
        yield return ["gpt-oss-harmony", "<|start|>assistant<|channel|>analysis<|message|>reason" + Answer("gpt-oss-harmony")];
        foreach (string marker in new[] { "<tool_call>", "<|im_end|>" })
        {
            for (int length = 2; length < marker.Length; length++)
            {
                yield return ["qwen-json", "answer" + marker[..length]];
            }
        }

        for (int length = 2; length < "<|return|>".Length; length++)
        {
            yield return ["gpt-oss-harmony", "<|start|>assistant<|channel|>final<|message|>answer" + "<|return|>"[..length]];
        }
    }

    [TestMethod]
    [DynamicData(nameof(ValidCases))]
    public void EverySplit_MatchesCompleteParsingAndWithholdsCalls(string profile, string prefix, string raw, bool required)
    {
        IModelInfo model = Model(profile);
        LLamaToolProtocol tools = LLamaRequest.Create(model, [new ChatMessage(ChatRole.User, "q")], Options(required)).Tools!;
        ChatMessage expected = tools.Parse(raw, model, "fixed-id", prefix);
        for (int split = 0; split <= raw.Length; split++)
        {
            Verify([raw[..split], raw[split..]], $"split {split}");
        }

        Verify(raw.Select(c => c.ToString()), "one UTF-16 code unit at a time");

        void Verify(IEnumerable<string> chunks, string context)
        {
            List<AIContent> emitted = [];
            bool completing = false;
            LLamaToolResponseParser parser = new(tools, model, "fixed-id", prefix, content =>
            {
                if (content is FunctionCallContent)
                {
                    Assert.IsTrue(completing, context);
                }

                if (!completing && profile == "generic-json")
                {
                    Assert.Fail("Generic protocol content escaped before validation.");
                }

                if (content is TextContent text)
                {
                    new UTF8Encoding(false, true).GetBytes(text.Text);
                }

                if (content is TextReasoningContent reasoning)
                {
                    new UTF8Encoding(false, true).GetBytes(reasoning.Text);
                }

                emitted.Add(content);
            });
            foreach (string chunk in chunks)
            {
                parser.Append(chunk);
            }

            Assert.IsEmpty(emitted.OfType<FunctionCallContent>(), context);
            completing = true;
            ChatMessage parsed = parser.Complete(raw);
            Assert.AreEqual(expected.RawRepresentation, parsed.RawRepresentation, context);
            Assert.AreEqual(Project(expected.Contents), Project(emitted), context);
        }
    }

    [TestMethod]
    [DynamicData(nameof(ValidCases))]
    public async Task EquivalentGenerations_PreserveContentUsageFinishAndReplay(string profile, string prefix, string raw, bool required)
    {
        ScriptedToken[] tokens = [new(raw[..(raw.Length / 2)]), new(raw[(raw.Length / 2)..]), new("", true)];
        ScriptedBackend complete = new() { PromptFactory = (_, _) => new ScriptedPreparedPrompt { AssistantPrefix = prefix }, Tokens = tokens };
        ScriptedBackend streaming = new() { PromptFactory = (_, _) => new ScriptedPreparedPrompt { AssistantPrefix = prefix }, Tokens = tokens };
        Queue<ScriptedBackend> backends = new([complete, streaming]);
        using LLamaChatClient client = new(Model(profile), 4096, _ => backends.Dequeue());
        ChatOptions options = Options(required);
        ChatMessage[] history = [new(ChatRole.User, "q")];
        ChatResponse expected = await client.GetResponseAsync(history, options);
        List<ChatResponseUpdate> updates = await Collect(client.GetStreamingResponseAsync(history, options));
        ChatResponse actual = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual(Project(expected.Messages.Single().Contents, expected.ResponseId), Project(actual.Messages.Single().Contents, actual.ResponseId));
        Assert.AreEqual(JsonSerializer.Serialize(expected.Usage), JsonSerializer.Serialize(actual.Usage));
        Assert.AreEqual(expected.FinishReason, actual.FinishReason);
        Assert.AreEqual(expected.ModelId, actual.ModelId);
        Assert.AreEqual(expected.Messages.Single().RawRepresentation, actual.Messages.Single().RawRepresentation);
        Assert.AreEqual(actual.Messages.Single().RawRepresentation, actual.Messages.Single().AdditionalProperties![LLamaConverter.RawResponseProperty]);
        foreach (FunctionCallContent call in updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>())
        {
            Assert.AreEqual(3, streaming.Samples);
            Assert.IsTrue(streaming.Disposed && streaming.PerformanceRead);
            Assert.AreEqual(1, updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Count(c => c.CallId == call.CallId));
            Assert.AreSame(call, actual.Messages.Single().Contents.OfType<FunctionCallContent>().Single(c => c.CallId == call.CallId));
        }

        Assert.HasCount(1, updates.Where(u => u.FinishReason is not null).ToList());
        Assert.HasCount(1, updates.SelectMany(u => u.Contents).OfType<UsageContent>().ToList());
    }

    [TestMethod]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public async Task NativeText_ArrivesBeforeGenerationAndValidationFinish(string profile)
    {
        string first = profile.StartsWith("qwen", StringComparison.Ordinal) ? "<think>reason 😀" :
            profile == "gpt-oss-harmony" ? "<|start|>assistant<|channel|>analysis<|message|>reason 😀" : "answer 😀";
        string last = profile.StartsWith("qwen", StringComparison.Ordinal) ? "</think>" + Call(profile) :
            profile == "gpt-oss-harmony" ? "<|end|>" + Call(profile) : " continued<|eot_id|>";
        using ManualResetEventSlim release = new();
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            PromptFactory = (_, _) => new ScriptedPreparedPrompt(), Tokens = [new ScriptedToken(first), new ScriptedToken(last), new ScriptedToken("", true)],
            OnSample = () =>
            {
                if (backend!.Samples == 1)
                {
                    Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
                }
            }
        };
        using LLamaChatClient client = new(Model(profile), 4096, _ => backend);
        await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options()).GetAsyncEnumerator();
        try
        {
            Assert.IsTrue(await stream.MoveNextAsync());
            Assert.AreEqual(1, backend.Samples, "Native text was buffered until generation completed.");
            Assert.IsFalse(backend.PerformanceRead);
            StringAssert.Contains(stream.Current.Text + string.Concat(stream.Current.Contents.OfType<TextReasoningContent>().Select(c => c.Text)), "😀");
            Assert.IsEmpty(stream.Current.Contents.OfType<FunctionCallContent>());
        }
        finally
        {
            release.Set();
        }

        while (await stream.MoveNextAsync())
        {
        }
    }

    [TestMethod]
    [DataRow("generic-json", false)]
    [DataRow("qwen-json", false)]
    [DataRow("qwen-xml", false)]
    [DataRow("llama3-json", false)]
    [DataRow("gpt-oss-harmony", false)]
    [DataRow("generic-json", true)]
    [DataRow("qwen-json", true)]
    [DataRow("qwen-xml", true)]
    [DataRow("llama3-json", true)]
    [DataRow("gpt-oss-harmony", true)]
    public async Task OutputLimitsAndInvisibleSamples_HaveEqualUsageAndFinish(string profile, bool calls)
    {
        string raw = calls ? Call(profile) : Answer(profile);
        Queue<ScriptedBackend> backends = new(Enumerable.Range(0, 2).Select(_ => new ScriptedBackend
        {
            PromptFactory = (_, _) => new ScriptedPreparedPrompt { InputTokenCount = 117, ContextTokenCount = 173, NextPosition = 31 },
            Tokens = [new ScriptedToken(""), new ScriptedToken(raw[..(raw.Length / 2)]), new ScriptedToken(raw[(raw.Length / 2)..]), new ScriptedToken("must not sample")]
        }));
        using LLamaChatClient client = new(Model(profile), 4096, _ => backends.Dequeue());
        ChatOptions options = Options();
        options.MaxOutputTokens = 3;
        ChatResponse expected = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")], options);
        ChatResponse actual = (await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], options))).ToChatResponseWithRawRepresentation();
        Assert.AreEqual(Project(expected.Messages.Single().Contents, expected.ResponseId), Project(actual.Messages.Single().Contents, actual.ResponseId));
        Assert.AreEqual(JsonSerializer.Serialize(expected.Usage), JsonSerializer.Serialize(actual.Usage));
        Assert.AreEqual(117L, actual.Usage!.InputTokenCount);
        Assert.AreEqual(3L, actual.Usage.OutputTokenCount);
        Assert.AreEqual(calls ? ChatFinishReason.ToolCalls : ChatFinishReason.Length, actual.FinishReason);
        Assert.AreEqual(expected.FinishReason, actual.FinishReason);
    }

    [TestMethod]
    [DataRow("generic-json")]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public async Task StreamedCalls_RemainManualAndReplayWithOriginalIds(string profile)
    {
        int invocations = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            invocations++;
            return new { city, marker = "ORCHID742" };
        }, "weather");
        ScriptedBackend first = GenericFunctionTests.Backend(Call(profile));
        ScriptedBackend next = GenericFunctionTests.Backend(Answer(profile, "ORCHID742"));
        Queue<ScriptedBackend> backends = new([first, next]);
        using LLamaChatClient client = new(Model(profile), 4096, _ => backends.Dequeue());
        Conversation conversation = new(client);
        ChatOptions options = new() { Tools = [function] };
        List<ChatResponseUpdate> updates = await Collect(conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "q"), options));
        FunctionCallContent published = updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Single();
        FunctionCallContent saved = conversation.Messages[^1].Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual(published.CallId, saved.CallId);
        Assert.AreEqual(0, invocations);
        Assert.AreEqual(updates[^1].RawRepresentation, conversation.Messages[^1].RawRepresentation);
        object? result = await function.InvokeAsync(new AIFunctionArguments(saved.Arguments));
        await Collect(conversation.CompleteStreamingAsync(FunctionReplayTests.Result(result, saved.CallId), options));
        Assert.AreEqual(1, invocations);
        Assert.AreEqual("ORCHID742", conversation.Messages[^1].Text);
        LLamaFunctionCallPart replay = next.PreparedRequest!.Messages.SelectMany(m => m.Parts).OfType<LLamaFunctionCallPart>().Single();
        Assert.AreEqual(saved.CallId, replay.CallId);
        Assert.AreEqual("Seattle", replay.Arguments.GetProperty("city").GetString());
        StringAssert.Contains(profile == "generic-json" ? string.Concat(next.FormattedHistory!.Messages.Select(m => m.Content)) : next.TokenizedPrompt!, "ORCHID742");
    }

    [TestMethod]
    [DataRow("generic-json")]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    public async Task MultipleStreamedCalls_CanBeExecutedAndContinuedTogether(string profile)
    {
        int invoked = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            invoked++;
            return new { city, code = "ORCHID742" };
        }, "weather");
        string raw = profile == "generic-json"
            ? """{"kind":"tool_calls","calls":[{"name":"weather","arguments":{"city":"Seattle"}},{"name":"weather","arguments":{"city":"Paris"}}]}"""
            : Call(profile) + "\n" + Call(profile, "Paris");
        ScriptedBackend next = GenericFunctionTests.Backend(Answer(profile, "ORCHID742"));
        Queue<ScriptedBackend> backends = new([GenericFunctionTests.Backend(raw), next]);
        using LLamaChatClient client = new(Model(profile), 4096, _ => backends.Dequeue());
        Conversation conversation = new(client);
        ChatOptions options = new() { Tools = [function], AllowMultipleToolCalls = true };
        List<ChatResponseUpdate> updates = await Collect(conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.User, "q"), options));
        FunctionCallContent[] calls = conversation.Messages[^1].Contents.OfType<FunctionCallContent>().ToArray();
        Assert.HasCount(2, calls);
        Assert.AreEqual(0, invoked);
        List<AIContent> results = [];
        for (int index = 0; index < calls.Length; index++)
        {
            Assert.AreEqual(updates[0].ResponseId + ":" + index, calls[index].CallId);
            results.Add(new FunctionResultContent(calls[index].CallId, await function.InvokeAsync(new AIFunctionArguments(calls[index].Arguments))));
        }

        await Collect(conversation.CompleteStreamingAsync(new ChatMessage(ChatRole.Tool, results), options));
        Assert.AreEqual(2, invoked);
        Assert.AreEqual("ORCHID742", conversation.Messages[^1].Text);
        CollectionAssert.AreEqual(calls.Select(c => c.CallId).ToArray(), next.PreparedRequest!.Messages.SelectMany(m => m.Parts).OfType<LLamaFunctionResultPart>().Select(r => r.CallId).ToArray());
    }

    [TestMethod]
    [DynamicData(nameof(InvalidCases))]
    public async Task MalformedOutput_WithholdsCallsAndSuccessfulCompletion(string profile, string raw)
    {
        ScriptedBackend complete = new() { PromptFactory = (_, _) => new ScriptedPreparedPrompt(), Tokens = [new ScriptedToken(raw), new ScriptedToken("", true)] };
        ScriptedBackend streaming = new() { PromptFactory = (_, _) => new ScriptedPreparedPrompt(), Tokens = [.. raw.Select(c => new ScriptedToken(c.ToString())), new ScriptedToken("", true)] };
        ScriptedBackend recovery = GenericFunctionTests.Backend(Answer(profile));
        Queue<ScriptedBackend> backends = new([complete, streaming, recovery]);
        using LLamaChatClient client = new(Model(profile), 4096, _ => backends.Dequeue());
        List<ChatResponseUpdate> updates = [];
        SimulacrumChatException expected = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")], Options()));
        SimulacrumChatException actual = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(async () =>
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "q")], Options()))
            {
                updates.Add(update);
            }
        });
        Assert.AreEqual(raw, expected.Data[LLamaConverter.RawResponseProperty]);
        Assert.AreEqual(raw, actual.Data[LLamaConverter.RawResponseProperty]);
        Assert.IsEmpty(updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>());
        Assert.IsEmpty(updates.SelectMany(u => u.Contents).OfType<UsageContent>());
        Assert.IsFalse(updates.Any(u => u.FinishReason is not null || u.RawRepresentation is not null));
        Assert.IsFalse(updates.Any(u => u.Text.Contains('<') || u.Contents.OfType<TextReasoningContent>().Any(c => c.Text.Contains('<'))));
        Assert.IsTrue(complete.Disposed && streaming.Disposed);
        Assert.AreEqual("done", (await client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")], Options())).Text);
    }

    internal static IModelInfo Model(string profile) => profile == "generic-json" ? GenericFunctionTests.Model() : NativeFunctionTests.Model(profile);

    internal static string Call(string profile, string city = "Seattle") => profile == "generic-json"
        ? GenericFunctionTests.Envelope(JsonSerializer.Serialize(new { city }))
        : profile == "qwen-xml"
            ? NativeFunctionTests.Call(profile).Replace("Seattle", city, StringComparison.Ordinal)
            : NativeFunctionTests.Call(profile, JsonSerializer.Serialize(new { city }));

    internal static string Answer(string profile, string answer = "done") => profile switch
    {
        "generic-json" => JsonSerializer.Serialize(new { kind = "answer", text = answer }),
        "gpt-oss-harmony" => "<|start|>assistant<|channel|>final<|message|>" + answer + "<|return|>",
        _ => answer
    };

    internal static async Task<List<ChatResponseUpdate>> Collect(IAsyncEnumerable<ChatResponseUpdate> stream)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in stream)
        {
            updates.Add(update);
        }

        return updates;
    }

    private static ChatOptions Options(bool required = false) => new() { Tools = [GenericFunctionTests.Function()], ToolMode = required ? ChatToolMode.RequireAny : ChatToolMode.Auto };

    private static string Project(IEnumerable<AIContent> contents, string? responseId = null)
    {
        List<(string Kind, string Value)> values = [];
        foreach (AIContent content in contents)
        {
            (string kind, string value) = content switch
            {
                TextContent text => ("text", text.Text),
                TextReasoningContent reasoning => ("reasoning", reasoning.Text),
                FunctionCallContent call => ("call", JsonSerializer.Serialize(new { id = responseId is null ? call.CallId : call.CallId.Replace(responseId, "response", StringComparison.Ordinal), call.Name, call.Arguments })),
                _ => throw new InvalidOperationException(content.GetType().Name)
            };
            if (kind != "call" && values.Count > 0 && values[^1].Kind == kind)
            {
                values[^1] = (kind, values[^1].Value + value);
            }
            else
            {
                values.Add((kind, value));
            }
        }

        return JsonSerializer.Serialize(values.Select(v => new { v.Kind, v.Value }));
    }
}