using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Providers.Anthropic;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Core.Extensions;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class CloudRequestTests
{
    internal const string ModelId = "new/model-or-deployment";
    private static readonly string[] Adapters = ["Responses", "Completions", "Messages", "OpenRouterMessages", "OpenRouterEndpointMessages", "AzureMessages", "Google"];

    public static IEnumerable<object[]> Requests =>
        from adapter in Adapters
        from streaming in new[] { false, true }
        from explicitOptions in new[] { false, true }
        select new object[] { adapter, streaming, explicitOptions };

    [TestMethod]
    [DynamicData(nameof(Requests))]
    public async Task Requests_OnlySerializeCallerSettingsRegardlessOfMetadata(string adapter, bool streaming, bool explicitOptions)
    {
        string? previous = null;
        foreach (ModelInfo? model in Descriptors())
        {
            using ScriptedHttpHandler handler = Rejection();
            using IChatClient client = CreateClient(adapter, handler, model);
            ChatOptions? options = explicitOptions ? ExplicitOptions(adapter) : RequiresBudget(adapter) ? new() { MaxOutputTokens = 123 } : null;
            await Assert.ThrowsAsync<Exception>(() => Send(client, streaming, options));
            Assert.HasCount(1, handler.Requests, "The request must reach the service even with conflicting metadata.");
            string body = handler.Requests.Single().Body!;
            if (previous is not null) Assert.AreEqual(previous, body);
            previous = body;
            Assert.AreSame(model, client.GetService(typeof(ModelInfo)));
            ChatClientMetadata metadata = (ChatClientMetadata)client.GetService(typeof(ChatClientMetadata))!;
            Assert.AreEqual(ModelId, metadata.DefaultModelId);
            Assert.IsNotNull(metadata.ProviderUri);
            Assert.AreEqual(adapter switch
            {
                "Messages" => "Anthropic", "OpenRouterMessages" => "OpenRouter", "OpenRouterEndpointMessages" => "openrouter.ai", "AzureMessages" => "Azure", "Google" => "Google", _ => "OpenAI"
            }, metadata.ProviderName);

            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            JsonElement settings = adapter == "Google" && root.TryGetProperty("generationConfig", out JsonElement config) ? config : root;
            string topP = adapter == "Google" ? "topP" : "top_p";
            string budget = adapter switch { "Responses" => "max_output_tokens", "Completions" => "max_completion_tokens", "Google" => "maxOutputTokens", _ => "max_tokens" };
            if (adapter != "Google") Assert.AreEqual(ModelId, root.GetProperty("model").GetString());
            else StringAssert.Contains(handler.Requests.Single().Uri!.AbsolutePath, "new/model-or-deployment:");

            if (explicitOptions)
            {
                Assert.AreEqual(0f, settings.GetProperty("temperature").GetSingle());
                Assert.AreEqual(0f, settings.GetProperty(topP).GetSingle());
                Assert.AreEqual(123, settings.GetProperty(budget).GetInt32());
                AssertExplicitStructure(adapter, root, settings);
            }
            else
            {
                Assert.IsFalse(settings.TryGetProperty("temperature", out _));
                Assert.IsFalse(settings.TryGetProperty(topP, out _));
                Assert.IsFalse(settings.TryGetProperty("thinkingConfig", out _));
                foreach (string name in new[] { "reasoning", "reasoning_effort", "thinking", "output_config", "tool_choice", "toolConfig", "parallel_tool_calls" })
                    Assert.IsFalse(root.TryGetProperty(name, out _), name);
                if (adapter == "Responses")
                {
                    Assert.IsFalse(root.TryGetProperty("store", out _));
                    Assert.IsFalse(root.TryGetProperty("text", out _));
                }
                if (RequiresBudget(adapter)) Assert.AreEqual(123, root.GetProperty(budget).GetInt32());
                else Assert.IsFalse(settings.TryGetProperty(budget, out _));
            }
        }
    }

    public static IEnumerable<object[]> ToolRequests =>
        from adapter in Adapters
        from streaming in new[] { false, true }
        select new object[] { adapter, streaming };

    [TestMethod]
    [DynamicData(nameof(ToolRequests))]
    public async Task ToolsWithoutToolChoice_DoNotInjectAMode(string adapter, bool streaming)
    {
        using ScriptedHttpHandler handler = Rejection();
        using IChatClient client = CreateClient(adapter, handler);
        ChatOptions options = new() { Tools = [AIFunctionFactory.Create(() => "ok", "lookup")] };
        if (RequiresBudget(adapter)) options.MaxOutputTokens = 123;
        await Assert.ThrowsAsync<Exception>(() => Send(client, streaming, options));
        Assert.HasCount(1, handler.Requests);
        using JsonDocument document = JsonDocument.Parse(handler.Requests.Single().Body!);
        Assert.IsTrue(document.RootElement.TryGetProperty("tools", out _));
        Assert.IsFalse(document.RootElement.TryGetProperty("tool_choice", out _));
        Assert.IsFalse(document.RootElement.TryGetProperty("toolConfig", out _));
    }

    [TestMethod]
    [DynamicData(nameof(ToolRequests))]
    public async Task ExplicitToolChoiceWithoutTools_AndAdditionalSettingsArePreserved(string adapter, bool streaming)
    {
        using ScriptedHttpHandler handler = Rejection();
        using IChatClient client = CreateClient(adapter, handler);
        ChatOptions options = new() { ToolMode = ChatToolMode.None };
        if (RequiresBudget(adapter)) options.MaxOutputTokens = 123;
        if (adapter is "Completions" or "Google")
        {
            options.Seed = 0;
            options.FrequencyPenalty = 0;
            options.PresencePenalty = 0;
        }
        if (adapter is "Google" or "Messages" or "AzureMessages" or "OpenRouterMessages" or "OpenRouterEndpointMessages") options.TopK = 1;
        if (adapter is "Responses" or "Completions") options.AllowMultipleToolCalls = false;
        await Assert.ThrowsAsync<Exception>(() => Send(client, streaming, options));
        Assert.HasCount(1, handler.Requests);
        using JsonDocument document = JsonDocument.Parse(handler.Requests.Single().Body!);
        JsonElement root = document.RootElement;
        if (adapter == "Google")
        {
            Assert.AreEqual("NONE", root.GetProperty("toolConfig").GetProperty("functionCallingConfig").GetProperty("mode").GetString());
            JsonElement settings = root.GetProperty("generationConfig");
            Assert.AreEqual(0, settings.GetProperty("seed").GetInt32());
            Assert.AreEqual(0, settings.GetProperty("frequencyPenalty").GetInt32());
            Assert.AreEqual(0, settings.GetProperty("presencePenalty").GetInt32());
            Assert.AreEqual(1, settings.GetProperty("topK").GetInt32());
        }
        else if (adapter is "Responses" or "Completions")
        {
            Assert.AreEqual("none", root.GetProperty("tool_choice").GetString());
            Assert.IsFalse(root.GetProperty("parallel_tool_calls").GetBoolean());
            if (adapter == "Completions")
            {
                Assert.AreEqual(0, root.GetProperty("seed").GetInt32());
                Assert.AreEqual(0, root.GetProperty("frequency_penalty").GetInt32());
                Assert.AreEqual(0, root.GetProperty("presence_penalty").GetInt32());
            }
        }
        else
        {
            Assert.AreEqual("none", root.GetProperty("tool_choice").GetProperty("type").GetString());
            Assert.AreEqual(1, root.GetProperty("top_k").GetInt32());
        }
    }

    [TestMethod]
    [DataRow("Messages", false)]
    [DataRow("Messages", true)]
    [DataRow("AzureMessages", false)]
    [DataRow("AzureMessages", true)]
    public async Task RequiredBudget_MustComeFromCallerBeforeSending(string adapter, bool streaming)
    {
        foreach (ModelInfo? model in Descriptors())
        {
            using ScriptedHttpHandler handler = Rejection();
            using IChatClient client = CreateClient(adapter, handler, model);
            ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(() => Send(client, streaming));
            StringAssert.Contains(error.Message, "MaxOutputTokens");
            Assert.IsEmpty(handler.Requests);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Messages_RegistryLimitsDoNotSupplyARequestBudget(bool streaming)
    {
        using ScriptedHttpHandler handler = Rejection();
        using IChatClient client = new AnthropicMessagesChatClient(AnthropicTestSupport.Client(handler), ModelRegistry.Anthropic.ClaudeSonnet55);
        await Assert.ThrowsAsync<ArgumentException>(() => Send(client, streaming));
        Assert.IsEmpty(handler.Requests);
        await Assert.ThrowsAsync<Exception>(() => Send(client, streaming, new() { MaxOutputTokens = 321 }));
        Assert.HasCount(1, handler.Requests);
        using JsonDocument document = JsonDocument.Parse(handler.Requests.Single().Body!);
        Assert.AreEqual(321, document.RootElement.GetProperty("max_tokens").GetInt32());
    }

    [TestMethod]
    [DataRow(Provider.DeepSeek, false)]
    [DataRow(Provider.DeepSeek, true)]
    [DataRow(Provider.OpenRouter, false)]
    [DataRow(Provider.OpenRouter, true)]
    public async Task CompatibleCompletions_UseHostControlsWithoutInjectingReasoningDefaults(Provider provider, bool streaming)
    {
        string? previous = null;
        foreach (ModelInfo? model in Descriptors())
        {
            using ScriptedHttpHandler handler = Rejection();
            OpenAIClient sdk = new(new ApiKeyCredential("test-key"), new OpenAIClientOptions
            {
                Transport = new HttpClientPipelineTransport(new HttpClient(handler)), RetryPolicy = new ClientRetryPolicy(0)
            });
            using IChatClient client = new OpenAICompletionsChatClient(sdk.GetChatClient(ModelId), ModelId, model, provider);
            await Assert.ThrowsAsync<Exception>(() => Send(client, streaming, new()
            {
                MaxOutputTokens = 321, Reasoning = new() { Effort = ReasoningEffort.Low }
            }));
            Assert.HasCount(1, handler.Requests);
            string body = handler.Requests.Single().Body!;
            if (previous is not null) Assert.AreEqual(previous, body);
            previous = body;
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (provider == Provider.DeepSeek)
            {
                Assert.AreEqual(321, root.GetProperty("max_tokens").GetInt32());
                Assert.AreEqual("low", root.GetProperty("reasoning_effort").GetString());
            }
            else
            {
                Assert.AreEqual(321, root.GetProperty("max_completion_tokens").GetInt32());
                Assert.AreEqual("low", root.GetProperty("reasoning").GetProperty("effort").GetString());
                Assert.IsFalse(root.GetProperty("reasoning").TryGetProperty("summary", out _));
            }
            Assert.IsFalse(root.TryGetProperty("temperature", out _));
            Assert.IsFalse(root.TryGetProperty("top_p", out _));
            Assert.IsFalse(root.TryGetProperty("tool_choice", out _));
        }
    }

    [TestMethod]
    [DynamicData(nameof(ToolRequests))]
    public async Task InvalidOrUnrepresentableOptions_FailWithoutNetworkCalls(string adapter, bool streaming)
    {
        foreach (ModelInfo? model in Descriptors())
        {
            using ScriptedHttpHandler handler = Rejection();
            using IChatClient client = CreateClient(adapter, handler, model);
            foreach (ChatOptions options in new ChatOptions[]
                     {
                         new() { Temperature = -1 }, new() { Temperature = float.NaN }, new() { TopP = 2 },
                         new() { MaxOutputTokens = 0 }, new() { Reasoning = new() { Effort = (ReasoningEffort)999 } },
                         new() { ReasoningEffortOverride = "invalid" }
                     })
            {
                await Assert.ThrowsAsync<ArgumentException>(() => Send(client, streaming, options));
            }
            ChatOptions unrepresentable = adapter switch
            {
                "Responses" or "Completions" => new() { TopK = 1 },
                "Google" => new() { ReasoningEffortOverride = "max" },
                _ => new() { ReasoningEffortOverride = "minimal", MaxOutputTokens = 123 }
            };
            await Assert.ThrowsAsync<NotSupportedException>(() => Send(client, streaming, unrepresentable));
            ChatOptions unsupportedTool = new() { Tools = [new HostedCodeInterpreterTool()], MaxOutputTokens = 123 };
            if (adapter != "Google") await Assert.ThrowsAsync<NotSupportedException>(() => Send(client, streaming, unsupportedTool));
            if (adapter == "Google")
                await Assert.ThrowsAsync<NotSupportedException>(() => Send(client, streaming, new() { AllowMultipleToolCalls = false }));
            if (adapter.EndsWith("Messages", StringComparison.Ordinal))
                await Assert.ThrowsAsync<NotSupportedException>(() => Send(client, streaming, new() { AllowMultipleToolCalls = false, MaxOutputTokens = 123 }));
            Assert.IsEmpty(handler.Requests);
        }
    }

    [TestMethod]
    [DynamicData(nameof(ToolRequests))]
    public async Task IdOnlyClients_CanCompleteWithoutDescriptorService(string adapter, bool streaming)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(Success(adapter, streaming)));
        using IChatClient client = CreateClient(adapter, handler);
        Assert.IsNull(client.GetService(typeof(ModelInfo)));
        await Send(client, streaming, RequiresBudget(adapter) ? new() { MaxOutputTokens = 123 } : null);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task IdOnlyProviderFailure_RetainsHostEndpointAndExactId()
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(OpenAIResponsesTestSupport.Envelope("failed",
            OpenAIResponsesTestSupport.Error("unsupported_setting", "Service rejected the request.")));
        using IChatClient client = CreateClient("Responses", handler);
        SimulacrumChatException error = await Assert.ThrowsAsync<SimulacrumChatException>(() => Send(client, false));
        Assert.AreEqual(ModelId, error.ModelId);
        Assert.AreEqual(Provider.OpenAI, error.Provider);
        Assert.AreEqual("https://api.openai.com/v1/", error.ProviderUri!.AbsoluteUri);
        Assert.IsNull(error.Model);
        StringAssert.Contains(error.Message, "Service rejected");
    }

    internal static IEnumerable<ModelInfo?> Descriptors()
    {
        yield return null;
        yield return new(ModelId);
        yield return new(ModelId)
        {
            Capabilities = new() { Chat = true, Functions = true }, MaxOutputTokens = 1,
            Reasoning = ReasoningCapabilities.OptionalMax,
            Embedding = new() { DefaultDimensions = 2, SupportsDimensionReduction = true }
        };
        yield return new(ModelId)
        {
            Publisher = "unrelated", Capabilities = new() { Chat = false, Functions = false, Embeddings = false },
            MaxOutputTokens = 1, Reasoning = new() { IsSupported = false, CanDisable = true },
            Embedding = new() { DefaultDimensions = 1, SupportsDimensionReduction = false }
        };
    }

    internal static IChatClient CreateClient(string adapter, ScriptedHttpHandler handler, ModelInfo? descriptor = null)
    {
        OpenAIClient sdk = new(new ApiKeyCredential("test-key"), new OpenAIClientOptions
        {
            Transport = new HttpClientPipelineTransport(new HttpClient(handler)), RetryPolicy = new ClientRetryPolicy(0)
        });
        return adapter switch
        {
            "Responses" => new OpenAIResponsesChatClient(sdk.GetResponsesClient(), ModelId, descriptor),
            "Completions" => new OpenAICompletionsChatClient(sdk.GetChatClient(ModelId), ModelId, descriptor),
            "Messages" => new AnthropicMessagesChatClient(AnthropicTestSupport.Client(handler), ModelId, descriptor),
            "OpenRouterMessages" => new AnthropicMessagesChatClient(AnthropicTestSupport.Client(handler, "https://openrouter.ai/api/"),
                ModelId, descriptor, Provider.OpenRouter),
            "OpenRouterEndpointMessages" => new AnthropicMessagesChatClient(AnthropicTestSupport.Client(handler, "https://openrouter.ai/api/"),
                ModelId, descriptor, provider: null),
            "AzureMessages" => new AnthropicMessagesChatClient(AnthropicTestSupport.Client(handler, "https://azure.invalid/anthropic/"),
                ModelId, descriptor, Provider.Azure),
            "Google" => new GoogleInteractionsChatClient(GoogleTestSupport.Factory(handler)(), ModelId, descriptor),
            _ => throw new ArgumentOutOfRangeException(nameof(adapter))
        };
    }

    internal static async Task Send(IChatClient client, bool streaming, ChatOptions? options = null)
    {
        ChatMessage[] messages = [new(ChatRole.User, "Hello")];
        if (streaming)
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(messages, options)) { }
        }
        else
        {
            await client.GetResponseAsync(messages, options);
        }
    }

    internal static ScriptedHttpHandler Rejection() => new((_, _) => Task.FromResult(
        ScriptedHttpHandler.JsonResponse("""{"error":{"type":"invalid_request_error","message":"Service rejected the setting","code":400}}""", HttpStatusCode.BadRequest)));

    private static bool RequiresBudget(string adapter) => adapter is "Messages" or "AzureMessages";

    private static ChatOptions ExplicitOptions(string adapter) => new()
    {
        Temperature = 0, TopP = 0, MaxOutputTokens = 123,
        Reasoning = new() { Effort = ReasoningEffort.Low, Output = adapter == "Completions" ? null : ReasoningOutput.Summary },
        Tools = [AIFunctionFactory.Create(() => "ok", "lookup")], ToolMode = ChatToolMode.RequireSpecific("lookup"),
        AllowMultipleToolCalls = adapter == "Google" ? null : false
    };

    private static void AssertExplicitStructure(string adapter, JsonElement root, JsonElement settings)
    {
        if (adapter == "Responses")
        {
            Assert.AreEqual("low", root.GetProperty("reasoning").GetProperty("effort").GetString());
            Assert.AreEqual("concise", root.GetProperty("reasoning").GetProperty("summary").GetString());
            Assert.AreEqual("lookup", root.GetProperty("tool_choice").GetProperty("name").GetString());
        }
        else if (adapter == "Completions")
        {
            Assert.AreEqual("low", root.GetProperty("reasoning_effort").GetString());
            Assert.AreEqual("lookup", root.GetProperty("tool_choice").GetProperty("function").GetProperty("name").GetString());
        }
        else if (adapter == "Google")
        {
            Assert.AreEqual("LOW", settings.GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());
            Assert.IsTrue(settings.GetProperty("thinkingConfig").GetProperty("includeThoughts").GetBoolean());
            Assert.AreEqual("lookup", root.GetProperty("toolConfig").GetProperty("functionCallingConfig").GetProperty("allowedFunctionNames")[0].GetString());
        }
        else
        {
            Assert.AreEqual("adaptive", root.GetProperty("thinking").GetProperty("type").GetString());
            Assert.AreEqual("low", root.GetProperty("output_config").GetProperty("effort").GetString());
            Assert.AreEqual("lookup", root.GetProperty("tool_choice").GetProperty("name").GetString());
            Assert.IsTrue(root.GetProperty("tool_choice").GetProperty("disable_parallel_tool_use").GetBoolean());
        }
    }

    internal static HttpResponseMessage Success(string adapter, bool streaming) => adapter switch
    {
        "Responses" => streaming ? OpenAIResponsesTestSupport.SseResponse(OpenAIResponsesTestSupport.CompleteStream())
            : ScriptedHttpHandler.JsonResponse(OpenAIResponsesTestSupport.Envelope(output: $"[{OpenAIResponsesTestSupport.TextItem("ok")}]")),
        "Completions" => streaming ? AnthropicTestSupport.SseResponse(OpenAICompletionsTestSupport.CompleteStream())
            : ScriptedHttpHandler.JsonResponse("""{"id":"chat1","object":"chat.completion","created":1700000000,"model":"test-model","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}"""),
        "Google" => streaming ? GoogleInteractionsTestSupport.EventStream(GoogleTestSupport.Response("""[{"text":"ok"}]"""))
            : ScriptedHttpHandler.JsonResponse(GoogleTestSupport.Response("""[{"text":"ok"}]""")),
        _ => streaming ? AnthropicTestSupport.SseResponse(AnthropicStreamTestSupport.CompleteStream())
            : ScriptedHttpHandler.JsonResponse(AnthropicTestSupport.MessageResponse(AnthropicTestSupport.CanonicalUsage))
    };
}
