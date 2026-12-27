using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class NativeFunctionTests
{
    [TestMethod]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public async Task ReviewedTemplates_AreDetectedAndExplicitProfilesChecked(string profile)
    {
        ModelInfo model = Model(profile);
        Assert.AreEqual(profile, LLamaToolProfile.Get(model)!.Id);
        using GgufTestFiles files = new();
        files.Model(template: File.ReadAllText(Fixture(profile + ".jinja")), architecture: LLamaConverter.GetArchitecture(model));
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo inferred = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.IsTrue((inferred.Capabilities.Functions == true));
        LLamaCapabilityReport report = LLamaModelCapabilities.GetReport(inferred);
        Assert.AreEqual(LLamaSupportState.Supported, report.Functions.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Functions.Verification);
        Assert.AreEqual(profile, inferred.Properties![LLamaToolProfile.ProfileKey]);
        IReadOnlyDictionary<string, string> metadata = new Dictionary<string, string> { ["general.architecture"] = LLamaConverter.GetArchitecture(model), ["tokenizer.chat_template"] = File.ReadAllText(Fixture(profile + ".jinja")) };
        ModelInfo verified = LLamaModelCapabilities.VerifyText(inferred, new LLamaLoadedModelChecks(metadata, 4096, false, true, false, true));
        Assert.AreEqual(LLamaVerificationStatus.Verified, LLamaModelCapabilities.GetReport(verified).Functions.Verification);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Functions.Verification);
        Dictionary<string, string> altered = new(metadata) { ["tokenizer.chat_template"] = metadata["tokenizer.chat_template"] + " changed branch" };
        Assert.IsNull(LLamaToolProfile.Select("auto", altered));
        Assert.ThrowsExactly<InvalidOperationException>(() => LLamaToolProfile.Select(profile, altered));
        Assert.IsNotNull(LLamaToolProfile.Select("generic-json", altered));
        Assert.IsNull(LLamaToolProfile.Select("none", metadata));
        altered = new Dictionary<string, string>(metadata) { ["general.architecture"] = "unrelated" };
        Assert.IsNull(LLamaToolProfile.Select("auto", altered));
        Assert.ThrowsExactly<InvalidOperationException>(() => LLamaToolProfile.Select(profile, altered));
        string wrong = profile == "qwen-json" ? "qwen-xml" : "qwen-json";
        Assert.ThrowsExactly<InvalidOperationException>(() => LLamaToolProfile.Select(wrong, metadata));
        Dictionary<string, string> loadedAltered = new(metadata) { ["tokenizer.chat_template"] = "tools" };
        ModelInfo downgraded = LLamaModelCapabilities.VerifyText(inferred, new LLamaLoadedModelChecks(loadedAltered, 4096, false, true, false, true));
        Assert.IsFalse((downgraded.Capabilities.Functions == true));
    }

    [TestMethod]
    [DataRow("qwen-json", "qwen-json")]
    [DataRow("qwen-xml", "qwen-xml")]
    [DataRow("qwen-xml", "qwen38-xml")]
    [DataRow("llama3-json", "llama3-json")]
    [DataRow("llama3-json", "llama31-json")]
    [DataRow("gpt-oss-harmony", "gpt-oss-harmony")]
    public void ToolPrompts_MatchIndependentPinnedJinjaRendering(string profile, string fixture)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Fixture("request.json")));
        JsonElement function = document.RootElement.GetProperty("function");
        AIFunctionDeclaration declaration = AIFunctionFactory.CreateDeclaration("weather", function.GetProperty("description").GetString(), function.GetProperty("parameters"));
        foreach (string scenario in new[] { "initial", "replay", "history-only" })
        {
            List<ChatMessage> messages = [new(ChatRole.System, "Use the weather tool."), new(ChatRole.User, "What is the weather in Seattle?")];
            if (scenario != "initial")
            {
                JsonElement arguments = document.RootElement.GetProperty("messages")[2].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments");
                messages.Add(new ChatMessage(ChatRole.Assistant, [
                    new TextReasoningContent("Need current data."), new FunctionCallContent("imported", "weather",
                        arguments.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()))
                ]) { RawRepresentation = "discard this stale raw tool frame" });
                messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent("imported", new { temperature = 17, condition = "rain" })]));
            }

            LLamaRequest request = LLamaRequest.Create(Model(profile, fixture), messages, new ChatOptions { Tools = scenario == "history-only" ? null : [declaration] });
            LLamaPrompt actual = LLamaNativeToolRenderer.Render(request, date: new DateTime(2026, 10, 29));
            Assert.AreEqual(File.ReadAllText(Fixture(fixture + "-" + scenario + ".prompt")).Replace("\r\n", "\n"), actual.Text, scenario);
            Assert.IsFalse(actual.Text.Contains("discard this stale", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public void RequiredModes_UseGrammarAndNoToolRequestsKeepTextRenderer(string profile)
    {
        foreach (ChatToolMode mode in new ChatToolMode[] { ChatToolMode.Auto, ChatToolMode.None, ChatToolMode.RequireAny, ChatToolMode.RequireSpecific("weather") })
        {
            LLamaRequest request = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "question")], new ChatOptions { Tools = [GenericFunctionTests.Function()], ToolMode = mode });
            Assert.AreEqual(mode is RequiredChatToolMode, request.Tools!.Grammar.Length > 0);
            Assert.AreEqual(mode is RequiredChatToolMode, request.CreateBackendOptions()!.AdditionalProperties!.ContainsKey(LLamaToolProtocol.GrammarKey));
            LLamaPrompt prompt = LLamaNativeToolRenderer.Render(request);
            if (mode == ChatToolMode.None)
            {
                Assert.IsFalse(prompt.Text.Contains("function signatures", StringComparison.Ordinal));
                Assert.IsFalse(prompt.Text.Contains("Given the following functions", StringComparison.Ordinal));
                Assert.IsFalse(prompt.Text.Contains("namespace functions", StringComparison.Ordinal));
            }

            if (mode is RequiredChatToolMode && profile.StartsWith("qwen", StringComparison.Ordinal))
            {
                StringAssert.EndsWith(prompt.AssistantPrefix, "<tool_call>\n");
            }

            if (mode is RequiredChatToolMode && profile == "gpt-oss-harmony")
            {
                StringAssert.EndsWith(prompt.AssistantPrefix, "to=functions.");
            }
        }

        ScriptedBackend backend = new();
        LLamaRequest text = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "hello")]);
        Assert.IsNull(text.Tools);
        using LLamaTextPreparedPrompt promptText = LLamaTextPreparedPrompt.Create(backend, text, default);
        Assert.IsNotNull(backend.FormattedHistory);
        Assert.AreEqual("hello", backend.FormattedHistory.Messages.Single().Content);
    }

    [TestMethod]
    public void JsonArguments_AcceptProtocolStringsAndRejectDuplicateKeys()
    {
        foreach (string profile in new[] { "qwen-json", "llama3-json", "gpt-oss-harmony" })
        {
            LLamaToolProtocol tools = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()] }).Tools!;
            string value = profile == "gpt-oss-harmony" ? "Seattle <tool_call> Ω" : "Seattle </tool_call> <function=x> Ω";
            string arguments = JsonSerializer.Serialize(new { city = value });
            FunctionCallContent call = tools.Parse(Call(profile, arguments), Model(profile), "id").Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual(value, call.Arguments!["city"]);
            Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(Call(profile, "{\"city\":\"Seattle\",\"city\":\"London\"}"), Model(profile), "id"));
        }
    }

    [TestMethod]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public void NativeReplay_PreservesAttachmentsAndValidatesCorrelation(string profile)
    {
        List<ChatMessage> history =
        [
            new(ChatRole.User, "q"), new(ChatRole.Assistant, [
                new TextContent("Before "),
                new DataContent(Encoding.UTF8.GetBytes("one"), "text/plain") { Name = "notes.txt" },
                new FunctionCallContent("id", "weather", new Dictionary<string, object?> { ["city"] = "Seattle" })
            ]) { RawRepresentation = "stale frame" },
            new(ChatRole.Tool, [new FunctionResultContent("id", new AIContent[] { new TextContent("result "), new DataContent(Encoding.UTF8.GetBytes("two"), "text/plain") { Name = "result.txt" } })])
        ];
        LLamaRequest request = LLamaRequest.Create(Model(profile), history);
        string prompt = LLamaNativeToolRenderer.Render(request).Text;
        StringAssert.Contains(prompt, "notes.txt");
        StringAssert.Contains(prompt, "result.txt");
        StringAssert.Contains(prompt, "one");
        StringAssert.Contains(prompt, "two");
        Assert.IsFalse(prompt.Contains("stale frame", StringComparison.Ordinal));
        history[^1] = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("id", new { message = "weather failed" }) { Exception = new InvalidOperationException("failed") }]);
        string error = LLamaNativeToolRenderer.Render(LLamaRequest.Create(Model(profile), history)).Text;
        StringAssert.Contains(error, "is_error");
        StringAssert.Contains(error, "weather failed");
        history[^1] = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("orphan", "bad")]);
        Assert.ThrowsExactly<ArgumentException>(() => LLamaRequest.Create(Model(profile), history));
        Assert.ThrowsExactly<ArgumentException>(() => LLamaRequest.Create(Model(profile), history.Take(2).Append(new ChatMessage(ChatRole.User, "missing result"))));
    }

    [TestMethod]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public void ZeroArgumentCallsAndRequiredPrefixes_AreValidated(string profile)
    {
        foreach (string schema in new[] { GenericFunctionTests.EmptySchema, "true" })
        {
            LLamaRequest request = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function(schema)], ToolMode = ChatToolMode.RequireAny });
            LLamaPrompt prompt = LLamaNativeToolRenderer.Render(request);
            string raw = profile == "qwen-xml" ? "<tool_call><function=weather></function></tool_call>" : Call(profile, "{}");
            if (profile.StartsWith("qwen", StringComparison.Ordinal))
            {
                raw = raw["<tool_call>".Length..];
            }

            if (profile == "gpt-oss-harmony")
            {
                raw = raw["<|start|>assistant to=functions.".Length..];
            }

            FunctionCallContent call = request.Tools!.Parse(raw, Model(profile), "id", prompt.AssistantPrefix).Contents.OfType<FunctionCallContent>().Single();
            Assert.IsEmpty(call.Arguments!);
            Assert.AreEqual("id:0", call.CallId);
        }

        Assert.ThrowsExactly<ArgumentException>(() => LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()], ToolMode = ChatToolMode.RequireSpecific("missing") }));
    }

    [TestMethod]
    [DataRow("qwen-json", false)]
    [DataRow("qwen-json", true)]
    [DataRow("qwen-xml", false)]
    [DataRow("qwen-xml", true)]
    [DataRow("llama3-json", false)]
    [DataRow("llama3-json", true)]
    [DataRow("gpt-oss-harmony", false)]
    [DataRow("gpt-oss-harmony", true)]
    public async Task CompleteNativeCalls_ValidateAndReplayInBothModes(string profile, bool streaming)
    {
        int invocations = 0;
        AIFunction function = AIFunctionFactory.Create((string city) =>
        {
            invocations++;
            return city;
        }, "weather");
        ScriptedBackend backend = GenericFunctionTests.Backend(Call(profile));
        using LLamaChatClient client = new(Model(profile), 4096, _ => backend);
        List<ChatMessage> history = [new(ChatRole.User, "question")];
        ChatOptions options = new() { Tools = [function] };
        ChatResponse response = streaming ? await client.GetStreamingResponseAsync(history, options).ToChatResponseAsync() : await client.GetResponseAsync(history, options);
        FunctionCallContent call = response.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("weather", call.Name);
        Assert.AreEqual("Seattle", call.Arguments!["city"]);
        Assert.AreEqual(response.ResponseId + ":0", call.CallId);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.AreEqual(0, invocations);
        history.Add(response.Messages.Single());
        history.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, new { condition = "rain" })]));
        LLamaPrompt replay = LLamaNativeToolRenderer.Render(LLamaRequest.Create(Model(profile), history, options));
        StringAssert.Contains(replay.Text, "rain");
        StringAssert.Contains(replay.Text, "weather");
        Assert.IsFalse(backend.PreparedRequest!.CreateBackendOptions()!.Tools![0] is AIFunction);
    }

    [TestMethod]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public void Calls_RespectModeNameSchemaAndCompletion(string profile)
    {
        LLamaToolProtocol tools = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()] }).Tools!;
        foreach (string raw in new[] { Call(profile, name: "ghost"), Call(profile)[..^2] })
        {
            Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(raw, Model(profile), "id"), raw);
        }

        if (profile != "qwen-xml")
        {
            Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(Call(profile, "{\"city\":42}"), Model(profile), "id"));
        }

        tools = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()], ToolMode = ChatToolMode.None }).Tools!;
        Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(Call(profile), Model(profile), "id"));
        tools = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()], ToolMode = ChatToolMode.RequireAny }).Tools!;
        Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(profile == "gpt-oss-harmony" ? "<|start|>assistant<|channel|>final<|message|>hi<|return|>" : "hi", Model(profile), "id"));
    }

    [TestMethod]
    [DataRow("qwen-json")]
    [DataRow("qwen-xml")]
    public void QwenDialects_AreDistinctAndValidateMultipleCallsTogether(string profile)
    {
        LLamaToolProtocol tools = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()] }).Tools!;
        ChatMessage response = tools.Parse(Call(profile) + "\n" + Call(profile), Model(profile), "id");
        Assert.HasCount(2, response.Contents.OfType<FunctionCallContent>());
        Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(Call(profile == "qwen-json" ? "qwen-xml" : "qwen-json"), Model(profile), "id"));
        Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(Call(profile) + "\n" + Call(profile, name: "ghost"), Model(profile), "id"));
        tools = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()], AllowMultipleToolCalls = false }).Tools!;
        Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(Call(profile) + "\n" + Call(profile), Model(profile), "id"));
    }

    [TestMethod]
    [DataRow("llama3-json")]
    [DataRow("gpt-oss-harmony")]
    public void SingleCallTemplates_RejectExplicitAndHistoricalMultipleCalls(string profile)
    {
        Assert.ThrowsExactly<NotSupportedException>(() => LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()], AllowMultipleToolCalls = true }));
        List<ChatMessage> history =
        [
            new(ChatRole.User, "q"), new(ChatRole.Assistant, [new FunctionCallContent("a", "weather"), new FunctionCallContent("b", "weather")]),
            new(ChatRole.Tool, [new FunctionResultContent("a", "a"), new FunctionResultContent("b", "b")])
        ];
        Assert.ThrowsExactly<NotSupportedException>(() => LLamaRequest.Create(Model(profile), history));
    }

    [TestMethod]
    public void ReasoningAndHandoffFrames_ArePreservedWithoutProtocolLeaks()
    {
        foreach (string profile in new[] { "qwen-json", "qwen-xml", "gpt-oss-harmony" })
        {
            LLamaToolProtocol tools = LLamaRequest.Create(Model(profile), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()] }).Tools!;
            string raw = profile == "gpt-oss-harmony"
                ? "<|start|>assistant<|channel|>analysis<|message|>Need data.<|end|>" + Call(profile)
                : "<think>\nNeed data.\n</think>\n" + Call(profile);
            ChatMessage message = tools.Parse(raw, Model(profile), "id");
            Assert.AreEqual("Need data.", message.Contents.OfType<TextReasoningContent>().Single().Text);
            Assert.AreEqual("id:0", message.Contents.OfType<FunctionCallContent>().Single().CallId);
            Assert.IsFalse(message.Contents.OfType<TextContent>().Any());
        }

        LLamaToolProtocol harmony = LLamaRequest.Create(Model("gpt-oss-harmony"), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function()] }).Tools!;
        Assert.ThrowsExactly<SimulacrumChatException>(() => harmony.Parse(Call("gpt-oss-harmony").Replace("<|call|>", "<|end|>"), Model("gpt-oss-harmony"), "id"));
        Assert.ThrowsExactly<SimulacrumChatException>(() => harmony.Parse(Call("gpt-oss-harmony").Replace("functions.", "browser."), Model("gpt-oss-harmony"), "id"));
        Assert.ThrowsExactly<SimulacrumChatException>(() => harmony.Parse(Call("gpt-oss-harmony").Replace("assistant to=", "assistantish to="), Model("gpt-oss-harmony"), "id"));
        Assert.ThrowsExactly<SimulacrumChatException>(() => harmony.Parse(Call("gpt-oss-harmony").Replace("weather<|channel|>", "weather to=functions.ghost<|channel|>"), Model("gpt-oss-harmony"), "id"));
        ChatMessage reordered = harmony.Parse("<|start|>assistant<|channel|>commentary to=functions.weather<|message|>{\"city\":\"Seattle\"}<|call|>", Model("gpt-oss-harmony"), "id");
        Assert.HasCount(1, reordered.Contents.OfType<FunctionCallContent>());
    }

    [TestMethod]
    public void XmlValues_FollowReferencedNullableAndNestedJsonSchemas()
    {
        const string schema = """{"type":"object","properties":{"text":{"type":"string"},"count":{"$ref":"#/$defs/count"},"enabled":{"type":"boolean"},"nothing":{"type":["string","null"]},"items":{"type":"array","items":{"type":"integer"}},"config":{"type":"object"}},"$defs":{"count":{"type":"integer"}},"required":["text","count","enabled","nothing","items","config"],"additionalProperties":false}""";
        LLamaToolProtocol tools = LLamaRequest.Create(Model("qwen-xml"), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function(schema)] }).Tools!;
        const string raw = """<tool_call><function=weather><parameter=text>42</parameter><parameter=count>42</parameter><parameter=enabled>True</parameter><parameter=nothing>None</parameter><parameter=items>[1,2]</parameter><parameter=config>{"city":"Seattle"}</parameter></function></tool_call>""";
        FunctionCallContent call = tools.Parse(raw, Model("qwen-xml"), "id").Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("42", call.Arguments!["text"]);
        Assert.AreEqual(42, ((JsonElement)call.Arguments["count"]!).GetInt32());
        Assert.IsTrue((bool)call.Arguments["enabled"]!);
        Assert.IsNull(call.Arguments["nothing"]);
        Assert.AreEqual(2, ((JsonElement)call.Arguments["items"]!).GetArrayLength());
        Assert.AreEqual("Seattle", ((JsonElement)call.Arguments["config"]!).GetProperty("city").GetString());
        foreach (string invalid in new[] { raw.Replace("<parameter=count>42", "<parameter=count>1.2"), raw.Replace("</function>", "<parameter=text>again</parameter></function>"), raw.Replace("<parameter=count>", "<parameter=unknown>") })
        {
            Assert.ThrowsExactly<SimulacrumChatException>(() => tools.Parse(invalid, Model("qwen-xml"), "id"));
        }
    }

    [TestMethod]
    public void XmlUnionsAndEnums_GuideParameterConversion()
    {
        const string schema = """{"anyOf":[{"type":"object","properties":{"city":{"type":"string"},"value":{"anyOf":[{"type":"string","enum":["auto"]},{"type":"integer"}]}},"required":["city","value"],"additionalProperties":false}]}""";
        LLamaToolProtocol tools = LLamaRequest.Create(Model("qwen-xml"), [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Tools = [GenericFunctionTests.Function(schema)] }).Tools!;
        string raw = Call("qwen-xml").Replace("</function>", "<parameter=value>42</parameter></function>", StringComparison.Ordinal);
        FunctionCallContent number = tools.Parse(raw, Model("qwen-xml"), "id").Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("Seattle", number.Arguments!["city"]);
        Assert.AreEqual(42, ((JsonElement)number.Arguments["value"]!).GetInt32());
        FunctionCallContent text = tools.Parse(raw.Replace(">42<", ">auto<", StringComparison.Ordinal), Model("qwen-xml"), "id").Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("auto", text.Arguments!["value"]);
    }

    internal static string Fixture(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "tool-profiles", file);

    internal static ModelInfo Model(string profile, string? fixture = null)
    {
        string architecture = profile.StartsWith("qwen", StringComparison.Ordinal) ? "qwen35" : profile == "llama3-json" ? "llama" : "gpt-oss";
        return new ModelInfo("renamed-model")
        {
            Publisher = ModelPublishers.Unknown,
            Name = "Renamed Model",
            MaxOutputTokens = 4096,
            ContextLength = 4096,
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Properties = new Dictionary<string, object>
            {
                ["arch"] = architecture, [LLamaToolProfile.TemplateKey] = File.ReadAllText(Fixture((fixture ?? profile) + ".jinja")),
                ["llama.options"] = new LLamaModelOptions { ToolProfile = profile }
            },
            Capabilities = new ModelCapabilities { Chat = true, Functions = true },
            Reasoning = ReasoningCapabilities.None
        };
    }

    internal static string Call(string profile, string arguments = "{\"city\":\"Seattle\"}", string name = "weather") => profile switch
    {
        "qwen-json" => "<tool_call>\n{\"name\":\"" + name + "\",\"arguments\":" + arguments + "}\n</tool_call>",
        "qwen-xml" => "<tool_call>\n<function=" + name + ">\n<parameter=city>\nSeattle\n</parameter>\n</function>\n</tool_call>",
        "llama3-json" => "{\"name\":\"" + name + "\",\"parameters\":" + arguments + "}",
        _ => "<|start|>assistant to=functions." + name + "<|channel|>commentary json<|message|>" + arguments + "<|call|>"
    };
}