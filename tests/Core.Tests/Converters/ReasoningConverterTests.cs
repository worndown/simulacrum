using System.ClientModel.Primitives;
using System.Text.Json;
using Anthropic.Models.Messages;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Extensions;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class ReasoningConverterTests
{
    [TestMethod]
    public void AbsentControls_PreserveConverterDefaults()
    {
        foreach (ReasoningCapabilities capabilities in new[]
                 {
                     ReasoningCapabilities.None, ReasoningCapabilities.OptionalMax, new ReasoningCapabilities { IsSupported = true }
                 })
        {
            ModelInfo model = ReasoningTestSupport.Model(capabilities);
            foreach (ChatOptions? options in new ChatOptions?[] { null, new(), new() { Reasoning = new ReasoningOptions() }, new() { ReasoningEffortOverride = "" } })
            {
                Assert.IsNull(OpenAIResponsesConverter.ToResponseCreationOptions([], options, model).ReasoningOptions);
                Assert.IsNull(AnthropicConverter.ToMessageCreateParams([], model, Budget(options)).Thinking);
                Assert.IsNull(GoogleInteractionsConverter.CreateRequest(model, [], options).Config.ThinkingConfig);
                using OpenAICompletionsChatClient client = new("test-key", model);
                JsonElement json = Serialize(client.ToOpenAIChatCompletionOptions(options));
                Assert.IsFalse(json.TryGetProperty("reasoning_effort", out _));
                Assert.IsFalse(json.TryGetProperty("thinking", out _));
            }
        }
    }

    [TestMethod]
    [DataRow("minimal", "minimal")]
    [DataRow("max", "max")]
    public void Responses_OverrideReplacesOrdinaryEffort(string effortOverride, string expected)
    {
        ModelInfo model = ReasoningTestSupport.Model(new ReasoningCapabilities
        {
            IsSupported = true, MinimalReasoning = true, MaxReasoning = true, SupportedEfforts = [ReasoningEffort.High]
        });
        ChatOptions options = new() { ReasoningEffortOverride = effortOverride, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } };
        JsonElement json = Serialize(OpenAIResponsesConverter.ToResponseCreationOptions([], options, model));
        Assert.AreEqual(expected, json.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.AreEqual(ReasoningEffort.None, options.Reasoning.Effort);
    }

    [TestMethod]
    [DataRow(ReasoningOutput.None, null)]
    [DataRow(ReasoningOutput.Summary, "concise")]
    [DataRow(ReasoningOutput.Full, "detailed")]
    public void Responses_OutputUsesNativeSummaryControls(ReasoningOutput output, string? expected)
    {
        ChatOptions options = new() { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High, Output = output } };
        JsonElement reasoning = Serialize(OpenAIResponsesConverter.ToResponseCreationOptions([], options,
            ModelRegistry.OpenAI.Gpt61Sol)).GetProperty("reasoning");
        Assert.AreEqual("high", reasoning.GetProperty("effort").GetString());
        if (expected is null)
        {
            Assert.IsFalse(reasoning.TryGetProperty("summary", out _));
        }
        else
        {
            Assert.AreEqual(expected, reasoning.GetProperty("summary").GetString());
        }
    }

    [TestMethod]
    [DataRow(ReasoningEffort.Low, "low")]
    [DataRow(ReasoningEffort.High, "high")]
    public void DeepSeek_PreservesAdvertisedStandardEfforts(ReasoningEffort effort, string expected)
    {
        using OpenAICompletionsChatClient client = new(new Uri("https://api.deepseek.com/"), "test-key", ModelRegistry.DeepSeek.DeepSeek4Flash, Provider.DeepSeek);
        JsonElement json = Serialize(client.ToOpenAIChatCompletionOptions(new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = effort } }));
        Assert.AreEqual(expected, json.GetProperty("reasoning_effort").GetString());
    }

    [TestMethod]
    public void Completions_SeparateMaxAndExtraHighAndRestrictDeepSeekDisabling()
    {
        using OpenAICompletionsChatClient deepSeek = new(new Uri("https://api.deepseek.com/"), "test-key", ModelRegistry.DeepSeek.DeepSeek4Flash, Provider.DeepSeek);
        JsonElement max = Serialize(deepSeek.ToOpenAIChatCompletionOptions(new ChatOptions
        {
            ReasoningEffortOverride = "max", Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Medium }
        }));
        Assert.AreEqual("max", max.GetProperty("reasoning_effort").GetString());
        JsonElement off = Serialize(deepSeek.ToOpenAIChatCompletionOptions(new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } }));
        Assert.AreEqual("disabled", off.GetProperty("thinking").GetProperty("type").GetString());
        Assert.IsFalse(off.TryGetProperty("reasoning_effort", out _));

        using OpenAICompletionsChatClient generic = new("test-key", ModelRegistry.OpenAI.Gpt54Mini);
        JsonElement extraHigh = Serialize(generic.ToOpenAIChatCompletionOptions(new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } }));
        Assert.AreEqual("xhigh", extraHigh.GetProperty("reasoning_effort").GetString());
        JsonElement genericOff = Serialize(generic.ToOpenAIChatCompletionOptions(new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } }));
        Assert.AreEqual("none", genericOff.GetProperty("reasoning_effort").GetString());
        Assert.IsFalse(genericOff.TryGetProperty("thinking", out _));

        using OpenAICompletionsChatClient otherHost = new(new Uri("https://other.invalid/"), "test-key", ModelRegistry.DeepSeek.DeepSeek4Flash);
        JsonElement otherOff = Serialize(otherHost.ToOpenAIChatCompletionOptions(new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } }));
        Assert.AreEqual("none", otherOff.GetProperty("reasoning_effort").GetString());
        Assert.IsFalse(otherOff.TryGetProperty("thinking", out _));
    }

    [TestMethod]
    public void Anthropic_DistinguishesExtraHighAndMaxAndHonorsDisplay()
    {
        MessageCreateParams extraHigh = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeSonnet55,
            new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.ExtraHigh } });
        Assert.AreEqual("xhigh", extraHigh.OutputConfig!.Effort?.Raw());
        MessageCreateParams max = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeSonnet55,
            new ChatOptions { MaxOutputTokens = 2048, ReasoningEffortOverride = "max", Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None, Output = ReasoningOutput.None } });
        Assert.AreEqual("max", max.OutputConfig!.Effort?.Raw());
        Assert.IsTrue(max.Thinking!.TryPickAdaptive(out ThinkingConfigAdaptive? adaptive));
        Assert.AreEqual("omitted", adaptive!.Display?.Raw());
        foreach (ReasoningOutput output in new[] { ReasoningOutput.Summary, ReasoningOutput.Full })
        {
            MessageCreateParams visible = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeSonnet55,
                new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Output = output } });
            Assert.IsTrue(visible.Thinking!.TryPickAdaptive(out adaptive));
            Assert.AreEqual("summarized", adaptive!.Display?.Raw());
            Assert.IsNull(visible.OutputConfig);
        }

        MessageCreateParams off = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeHaiku55,
            new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } });
        Assert.IsTrue(off.Thinking!.TryPickDisabled(out _));

        // The display request requires a thinking configuration, independently of metadata.
        ThinkingConfigParam hidden = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeHaiku55,
            new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Output = ReasoningOutput.None } }).Thinking!;
        Assert.IsTrue(hidden.TryPickAdaptive(out ThinkingConfigAdaptive? hiddenConfig));
        Assert.AreEqual("omitted", hiddenConfig!.Display?.Raw());
    }

    [TestMethod]
    public void Google_OutputOnlyAndMinimalControlsDoNotInventEffort()
    {
        foreach (ReasoningOutput output in Enum.GetValues<ReasoningOutput>())
        {
            ThinkingConfig config = GoogleInteractionsConverter.CreateRequest(ModelRegistry.Google.Gemini4Hydrogen, [],
                new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Output = output } }).Config.ThinkingConfig!;
            Assert.AreEqual(output != ReasoningOutput.None, config.IncludeThoughts);
            Assert.IsNull(config.ThinkingLevel);
        }

        ModelInfo minimal = ReasoningTestSupport.Model(new ReasoningCapabilities
        {
            IsSupported = true, MinimalReasoning = true, SupportedEfforts = [ReasoningEffort.High]
        }, ModelPublishers.Google);
        ThinkingConfig minimum = GoogleInteractionsConverter.CreateRequest(minimal, [],
            new ChatOptions { MaxOutputTokens = 2048, ReasoningEffortOverride = "minimal", Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None } }).Config.ThinkingConfig!;
        Assert.AreEqual(ThinkingLevel.Minimal, minimum.ThinkingLevel);
        ModelInfo optional = ReasoningTestSupport.Model(ReasoningCapabilities.Optional, ModelPublishers.Google);
        ThinkingConfig off = GoogleInteractionsConverter.CreateRequest(optional, [],
            new ChatOptions { MaxOutputTokens = 2048, Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None, Output = ReasoningOutput.Full } }).Config.ThinkingConfig!;
        Assert.AreEqual(0, off.ThinkingBudget);
        Assert.AreEqual(false, off.IncludeThoughts);
    }

    [TestMethod]
    public void UnsupportedOverrides_FailBeforeHistoryEnumeration()
    {
        ModelInfo capabilities = ReasoningTestSupport.Model(new ReasoningCapabilities
        {
            IsSupported = true, MinimalReasoning = true, MaxReasoning = true
        });
        Assert.ThrowsExactly<NotSupportedException>(() => GoogleInteractionsConverter.CreateRequest(capabilities, UnreadableHistory(), new ChatOptions { MaxOutputTokens = 2048, ReasoningEffortOverride = "max" }));
        Assert.ThrowsExactly<NotSupportedException>(() => AnthropicConverter.ToMessageCreateParams(UnreadableHistory(), capabilities, new ChatOptions { MaxOutputTokens = 2048, ReasoningEffortOverride = "minimal" }));
    }

    [TestMethod]
    public async Task CloudClients_ValidateBothPathsBeforeHistoryEnumeration()
    {
        using IChatClient responses = new OpenAIResponsesChatClient("test-key", ModelRegistry.OpenAI.Gpt54Mini);
        using IChatClient completions = new OpenAICompletionsChatClient("test-key", ModelRegistry.DeepSeek.DeepSeek4Flash);
        using IChatClient anthropic = new AnthropicMessagesChatClient("test-key", ModelRegistry.Anthropic.ClaudeSonnet55);
        using IChatClient google = new GoogleInteractionsChatClient("test-key", ModelRegistry.Google.Gemini4Hydrogen);
        foreach (IChatClient client in new[] { responses, completions, anthropic, google })
        {
            ChatOptions options = new() { ReasoningEffortOverride = "invalid" };
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetResponseAsync(UnreadableHistory(), options));
            await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(UnreadableHistory(), options).GetAsyncEnumerator();
            await Assert.ThrowsExactlyAsync<ArgumentException>(async () => { await stream.MoveNextAsync(); });
        }
    }

    [TestMethod]
    public void Responses_ReplayPreservesOriginalReasoningItem()
    {
        const string raw = """{"type":"reasoning","id":"rs1","summary":[{"type":"summary_text","text":"secret"}],"encrypted_content":"encrypted"}""";
        ReasoningResponseItem item = ModelReaderWriter.Read<ReasoningResponseItem>(BinaryData.FromString(raw))!;
        List<AIContent> contents = OpenAIResponsesConverter.ToAIContent(item);
        Assert.AreEqual("secret", ((TextReasoningContent)contents.Single()).Text);
        Assert.AreEqual("encrypted", ((TextReasoningContent)contents.Single()).ProtectedData);
        Assert.AreSame(item, contents.Single().RawRepresentation);
        JsonElement request = Serialize(OpenAIResponsesConverter.ToResponseCreationOptions([new ChatMessage(ChatRole.Assistant, contents)], null,
            ModelRegistry.OpenAI.Gpt61Sol));
        JsonElement replayed = request.GetProperty("input")[0];
        Assert.AreEqual("reasoning", replayed.GetProperty("type").GetString());
        Assert.AreEqual("rs1", replayed.GetProperty("id").GetString());
        Assert.AreEqual("encrypted", replayed.GetProperty("encrypted_content").GetString());
        Assert.AreEqual("secret", replayed.GetProperty("summary")[0].GetProperty("text").GetString());
    }

    private static JsonElement Serialize<T>(T value)
    {
        using JsonDocument json = JsonDocument.Parse(ModelReaderWriter.Write(value).ToString());
        return json.RootElement.Clone();
    }

    private static IEnumerable<ChatMessage> UnreadableHistory() => new UnreadableMessages();

    private sealed class UnreadableMessages : IEnumerable<ChatMessage>
    {
        public IEnumerator<ChatMessage> GetEnumerator()
            => throw new InvalidOperationException("History was enumerated before validation.");

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
