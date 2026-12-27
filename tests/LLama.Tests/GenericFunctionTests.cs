using System.Text.Json;
using LLama.Sampling;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class GenericFunctionTests
{
    internal const string EmptySchema = """{"type":"object","properties":{},"additionalProperties":false}""";
    internal const string CitySchema = """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"],"additionalProperties":false}""";

    [TestMethod]
    [DataRow("null")]
    [DataRow("auto")]
    [DataRow("require-any")]
    [DataRow("require-name")]
    public async Task ToolModes_ReturnValidatedCallsWithoutInvocation(string mode)
    {
        int invoked = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            invoked++;
            return city;
        }, "weather");
        ChatOptions options = new() { Tools = [function], ToolMode = Mode(mode) };
        ChatOptions? backendOptions = null;
        ScriptedBackend backend = Backend(Envelope("{\"city\":\"Seattle\"}"));
        using LLamaChatClient client = new(Model(), 4096, copy =>
        {
            backendOptions = copy;
            return backend;
        });
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options);
        FunctionCallContent call = response.Messages[0].Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("weather", call.Name);
        Assert.AreEqual("Seattle", call.Arguments!["city"]);
        Assert.AreEqual(response.ResponseId + ":0", call.CallId);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.AreEqual(2L, response.Usage!.OutputTokenCount);
        Assert.AreEqual(0, invoked);
        Assert.IsFalse(backendOptions!.Tools![0] is AIFunction);
        using DefaultSamplingPipeline pipeline = LLamaConverter.CreateSamplingPipeline(new Dictionary<string, string>(), backendOptions);
        Assert.AreEqual(backend.PreparedRequest!.Tools!.Grammar, pipeline.Grammar!.Gbnf);
        Assert.AreSame(function, options.Tools![0]);
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("auto")]
    [DataRow("none")]
    public async Task OptionalAndNoneModes_ExposeOnlyAnswerText(string mode)
    {
        using LLamaChatClient client = new(Model(), 4096, _ => Backend("""{"kind":"answer","text":"café 😀"}"""));
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], new ChatOptions { Tools = [Function()], ToolMode = Mode(mode) });
        Assert.AreEqual("café 😀", response.Text);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.HasCount(1, response.Messages[0].Contents);
    }

    [TestMethod]
    [DataRow("required-answer")]
    [DataRow("none-call")]
    [DataRow("wrong-required-name")]
    [DataRow("multiple-disabled")]
    public async Task GeneratedCalls_RespectToolModeAndMultipleCallLimit(string scenario)
    {
        ChatOptions options = new() { Tools = [Function(), Function(EmptySchema, "other")] };
        string raw = Envelope("{\"city\":\"Seattle\"}");
        switch (scenario)
        {
            case "required-answer":
                options.ToolMode = ChatToolMode.RequireAny;
                raw = """{"kind":"answer","text":"no"}""";
                break;
            case "none-call": options.ToolMode = ChatToolMode.None; break;
            case "wrong-required-name": options.ToolMode = ChatToolMode.RequireSpecific("other"); break;
            case "multiple-disabled":
                options.AllowMultipleToolCalls = false;
                raw = """{"kind":"tool_calls","calls":[{"name":"other","arguments":{}},{"name":"other","arguments":{}}]}""";
                break;
        }

        using LLamaChatClient client = new(Model(), 4096, _ => Backend(raw));
        await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MultipleCalls_HaveUniqueResponseScopedIds(bool explicitMultiple)
    {
        using LLamaChatClient client = new(Model(), 4096, _ => Backend("""{"kind":"tool_calls","calls":[{"name":"ping","arguments":{}},{"name":"ping","arguments":{}}]}"""));
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")],
            new ChatOptions { Tools = [Function(EmptySchema, "ping")], AllowMultipleToolCalls = explicitMultiple ? true : null });
        FunctionCallContent[] calls = response.Messages[0].Contents.OfType<FunctionCallContent>().ToArray();
        Assert.AreEqual(response.ResponseId + ":0", calls[0].CallId);
        Assert.AreEqual(response.ResponseId + ":1", calls[1].CallId);
        Assert.IsEmpty(calls[0].Arguments!);
    }

    [TestMethod]
    [DataRow("no-tools", "Required tool 'any'")]
    [DataRow("missing-name", "Required tool 'absent'")]
    [DataRow("duplicate-name", "unique: 'weather'")]
    [DataRow("hosted-tool", "AIFunctionDeclaration and AIFunction")]
    public async Task InvalidDeclarations_FailBeforeBackendCreation(string scenario, string diagnostic)
    {
        int created = 0;
        ChatOptions options = scenario switch
        {
            "no-tools" => new ChatOptions { ToolMode = ChatToolMode.RequireAny },
            "missing-name" => new ChatOptions { Tools = [Function()], ToolMode = ChatToolMode.RequireSpecific("absent") },
            "duplicate-name" => new ChatOptions { Tools = [Function(), Function()] },
            _ => new ChatOptions { Tools = [new HostedWebSearchTool()] }
        };
        using LLamaChatClient client = new(Model(), 4096, _ =>
        {
            created++;
            return new ScriptedBackend();
        });
        Exception error = scenario == "hosted-tool"
            ? await Assert.ThrowsExactlyAsync<NotSupportedException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options))
            : await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options));
        StringAssert.Contains(error.Message, diagnostic);
        Assert.AreEqual(0, created);
    }

    [TestMethod]
    [DataRow("not json")]
    [DataRow("{}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"ghost\",\"arguments\":{}}]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"weather\",\"arguments\":{}}]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"weather\",\"arguments\":{\"city\":1}}]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"weather\",\"arguments\":{\"city\":\"a\",\"extra\":1}}]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"weather\",\"arguments\":{\"city\":\"a\",\"city\":\"b\"}}]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"weather\",\"arguments\":null}]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"weather\",\"arguments\":[]}]}")]
    [DataRow("{\"kind\":\"tool_calls\",\"calls\":[{\"name\":\"weather\",\"arguments\":{\"city\":\"a\"}}")]
    [DataRow("{\"kind\":\"answer\",\"text\":null}")]
    [DataRow("{\"kind\":\"answer\",\"text\":1}")]
    [DataRow("{\"kind\":\"answer\",\"text\":\"ok\",\"extra\":1}")]
    [DataRow("{\"kind\":\"answer\",\"kind\":\"answer\",\"text\":\"ok\"}")]
    [DataRow("{\"kind\":\"answer\",\"text\":\"ok\"} trailing")]
    public async Task InvalidOutput_NeverBecomesExecutableCall(string raw)
    {
        using LLamaChatClient client = new(Model(), 4096, _ => Backend(raw));
        await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], new ChatOptions { Tools = [Function()] }));
    }

    [TestMethod]
    public async Task TruncatedPayload_FailsWithoutBreakingClient()
    {
        Queue<ScriptedBackend> backends = new([new ScriptedBackend { Tokens = [new ScriptedToken("{\"kind\":\"tool_calls\",")] }, Backend("""{"kind":"answer","text":"recovered"}""")]);
        using LLamaChatClient client = new(Model(), 4096, _ => backends.Dequeue());
        ChatOptions options = new() { Tools = [Function()], MaxOutputTokens = 1 };
        await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options));
        options.MaxOutputTokens = 2;
        Assert.AreEqual("recovered", (await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options)).Text);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ConversationGate_CompletesAutomaticAndManualRoundTrips(bool automatic)
    {
        int invoked = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            invoked++;
            return new { city, temperature = 18 };
        }, "weather");
        ChatOptions options = new() { Tools = [function] };
        ScriptedBackend final = Backend("""{"kind":"answer","text":"Seattle: 18 degrees"}""");
        Queue<ScriptedBackend> backends = new([Backend(Envelope("{\"city\":\"Seattle\"}")), final]);
        using LLamaChatClient client = new(Model(), 4096, _ => backends.Dequeue());
        Conversation conversation = new(client) { AutoInvokeTools = automatic };
        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(new ChatMessage(ChatRole.User, "Seattle weather?"), options);
        if (automatic)
        {
            Assert.AreEqual(1, invoked);
            Assert.HasCount(2, responses);
            Assert.HasCount(4, conversation.Messages);
            Assert.AreEqual("Seattle: 18 degrees", responses[^1].Text);
            FunctionCallContent call = conversation.Messages[1].Contents.OfType<FunctionCallContent>().Single();
            FunctionResultContent result = conversation.Messages[2].Contents.OfType<FunctionResultContent>().Single();
            Assert.AreEqual(call.CallId, result.CallId);
        }
        else
        {
            Assert.AreEqual(0, invoked);
            Assert.HasCount(1, responses);
            Assert.HasCount(2, conversation.Messages);
            FunctionCallContent call = responses[0].Messages[0].Contents.OfType<FunctionCallContent>().Single();
            object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
            Assert.AreEqual("Seattle: 18 degrees", (await conversation.CompleteAsync(new ChatMessage(ChatRole.Tool,
                [new FunctionResultContent(call.CallId, result)]), options)).Single().Text);
        }

        LLamaFunctionResultPart resultPart = (LLamaFunctionResultPart)final.PreparedRequest!.Messages[^1].Parts[0];
        Assert.AreEqual(18, resultPart.Result!.Value.GetProperty("temperature").GetInt32());
        StringAssert.Contains(final.FormattedHistory!.Messages[^1].Content, "\"name\":\"weather\"");
    }

    [TestMethod]
    public async Task OptIn_AdvertisesSupportWithoutClaimingTrainingVerification()
    {
        using GgufTestFiles files = new();
        files.Model();
        using LLamaModelProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ToolProfile = "generic-json" } }
        });
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo discovery = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.IsTrue(discovery.Capabilities.Functions == true);
        ModelInfo effective = LLamaModelCapabilities.VerifyText(discovery, new LLamaLoadedModelChecks(new Dictionary<string, string>(), 4096, false, true, false, true));
        Assert.IsTrue(effective.Capabilities.Functions == true);
        LLamaCapability capability = LLamaModelCapabilities.GetReport(effective).Functions;
        Assert.IsTrue(capability.IsSupported);
        Assert.AreEqual(LLamaSupportState.Unknown, capability.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, capability.Verification);
    }

    [TestMethod]
    public async Task ValidatedNumbers_PreservePrecisionInInvocationAndReplay()
    {
        const long value = 9007199254740993;
        AIFunction function = AIFunctionFactory.Create((long count) => count, "count");
        using LLamaChatClient client = new(Model(), 4096, _ => Backend(Envelope("{\"count\":9007199254740993}", "count")));
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], new ChatOptions { Tools = [function] });
        FunctionCallContent call = response.Messages[0].Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual(value, ((JsonElement)call.Arguments!["count"]!).GetInt64());
        object? result = await function.InvokeAsync(new AIFunctionArguments(call.Arguments));
        Assert.AreEqual(value, ((JsonElement)result!).GetInt64());
        LLamaRequest replay = LLamaRequest.Create(Model(), [response.Messages[0], FunctionReplayTests.Result(result, call.CallId)]);
        Assert.AreEqual(value, ((LLamaFunctionCallPart)replay.Messages[0].Parts[0]).Arguments.GetProperty("count").GetInt64());
    }

    internal static ModelInfo Model(ModelInfo? basic = null)
    {
        basic ??= LlamaTestSupport.Model();
        Dictionary<string, object> properties = basic.Properties?.ToDictionary() ?? [];
        properties["llama.options"] = new LLamaModelOptions { ToolProfile = "generic-json" };
        return new ModelInfo(basic.Id)
        {
            Publisher = basic.Publisher,
            Name = basic.Name,
            MaxOutputTokens = basic.ContextLength!.Value,
            ContextLength = basic.MaxOutputTokens,
            InputModality = basic.InputModality,
            OutputModality = basic.OutputModality,
            Properties = properties,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true },
            Reasoning = ReasoningCapabilities.None
        };
    }

    internal static AIFunctionDeclaration Function(string schema = CitySchema, string name = "weather")
        => AIFunctionFactory.CreateDeclaration(name, "A test function", JsonElement.Parse(schema));

    internal static ScriptedBackend Backend(string raw) => new() { Tokens = [new ScriptedToken(raw), new ScriptedToken("", true)] };

    internal static string Envelope(string arguments, string name = "weather")
        => "{\"kind\":\"tool_calls\",\"calls\":[{\"name\":" + JsonSerializer.Serialize(name) + ",\"arguments\":" + arguments + "}]}";

    internal static LLamaRequest Request(ChatOptions options) => LLamaRequest.Create(Model(), [new ChatMessage(ChatRole.User, "question")], options);

    private static ChatToolMode? Mode(string name) => name switch
    {
        "null" => null, "none" => ChatToolMode.None, "auto" => ChatToolMode.Auto,
        "require-name" => ChatToolMode.RequireSpecific("weather"), _ => ChatToolMode.RequireAny
    };
}