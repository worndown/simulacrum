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
using Simulacrum.AI.Extensions;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

#pragma warning disable OPENAI001

namespace Simulacrum.AI.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class ReasoningConverterTests
{
    [TestMethod]
    public void AbsentControlsPreserveDefaultsForEveryConverter()
    {
        foreach (ReasoningCapabilities capabilities in new[]
        {
            ReasoningCapabilities.None, ReasoningCapabilities.OptionalMax, new ReasoningCapabilities { IsSupported = true }
        })
        {
            IModelInfo model = ReasoningTestSupport.Model(capabilities);
            foreach (ChatOptions? options in new ChatOptions?[] { null, new(), new() { Reasoning = new() }, new() { ReasoningEffortOverride = "" } })
            {
                Assert.IsNull(OpenAIResponsesConverter.ToResponseCreationOptions([], options, model).ReasoningOptions);
                Assert.IsNull(AnthropicConverter.ToMessageCreateParams([], model, options).Thinking);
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
    public void ResponsesOverrideWinsAndSerializesWithoutOrdinaryEffort(string effortOverride, string expected)
    {
        IModelInfo model = ReasoningTestSupport.Model(new()
        {
            IsSupported = true, MinimalReasoning = true, MaxReasoning = true, SupportedEfforts = [ReasoningEffort.High]
        });
        ChatOptions options = new() { ReasoningEffortOverride = effortOverride, Reasoning = new() { Effort = ReasoningEffort.None } };
        JsonElement json = Serialize(OpenAIResponsesConverter.ToResponseCreationOptions([], options, model));
        Assert.AreEqual(expected, json.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.AreEqual(ReasoningEffort.None, options.Reasoning.Effort);
    }

    [TestMethod]
    [DataRow(ReasoningOutput.None, null)]
    [DataRow(ReasoningOutput.Summary, "concise")]
    [DataRow(ReasoningOutput.Full, "detailed")]
    public void ResponsesOutputUsesNativeSummaryControls(ReasoningOutput output, string? expected)
    {
        ChatOptions options = new() { Reasoning = new() { Effort = ReasoningEffort.High, Output = output } };
        JsonElement reasoning = Serialize(OpenAIResponsesConverter.ToResponseCreationOptions([], options,
            ModelRegistry.OpenAI.Gpt61Sol)).GetProperty("reasoning");
        Assert.AreEqual("high", reasoning.GetProperty("effort").GetString());
        if (expected is null) Assert.IsFalse(reasoning.TryGetProperty("summary", out _));
        else Assert.AreEqual(expected, reasoning.GetProperty("summary").GetString());
    }

    [TestMethod]
    [DataRow(ReasoningEffort.Low, "low")]
    [DataRow(ReasoningEffort.High, "high")]
    public void DeepSeekPreservesAdvertisedStandardEfforts(ReasoningEffort effort, string expected)
    {
        using OpenAICompletionsChatClient client = new("test-key", ModelRegistry.DeepSeek.DeepSeek4Flash);
        JsonElement json = Serialize(client.ToOpenAIChatCompletionOptions(new() { Reasoning = new() { Effort = effort } }));
        Assert.AreEqual(expected, json.GetProperty("reasoning_effort").GetString());
    }

    [TestMethod]
    public void CompletionsSeparateMaxAndExtraHighAndRestrictDeepSeekDisabling()
    {
        using OpenAICompletionsChatClient deepSeek = new("test-key", ModelRegistry.DeepSeek.DeepSeek4Flash);
        JsonElement max = Serialize(deepSeek.ToOpenAIChatCompletionOptions(new()
        {
            ReasoningEffortOverride = "max", Reasoning = new() { Effort = ReasoningEffort.Medium }
        }));
        Assert.AreEqual("max", max.GetProperty("reasoning_effort").GetString());
        JsonElement off = Serialize(deepSeek.ToOpenAIChatCompletionOptions(new() { Reasoning = new() { Effort = ReasoningEffort.None } }));
        Assert.AreEqual("disabled", off.GetProperty("thinking").GetProperty("type").GetString());
        Assert.IsFalse(off.TryGetProperty("reasoning_effort", out _));

        using OpenAICompletionsChatClient generic = new("test-key", ModelRegistry.OpenAI.Gpt54Mini);
        JsonElement extraHigh = Serialize(generic.ToOpenAIChatCompletionOptions(new() { Reasoning = new() { Effort = ReasoningEffort.ExtraHigh } }));
        Assert.AreEqual("xhigh", extraHigh.GetProperty("reasoning_effort").GetString());
        JsonElement genericOff = Serialize(generic.ToOpenAIChatCompletionOptions(new() { Reasoning = new() { Effort = ReasoningEffort.None } }));
        Assert.AreEqual("none", genericOff.GetProperty("reasoning_effort").GetString());
        Assert.IsFalse(genericOff.TryGetProperty("thinking", out _));
    }

    [TestMethod]
    public void AnthropicSeparatesExtraHighAndMaxAndHonorsDisplay()
    {
        MessageCreateParams extraHigh = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeSonnet55,
            new() { Reasoning = new() { Effort = ReasoningEffort.ExtraHigh } });
        Assert.AreEqual("xhigh", extraHigh.OutputConfig!.Effort?.Raw());
        MessageCreateParams max = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeSonnet55,
            new() { ReasoningEffortOverride = "max", Reasoning = new() { Effort = ReasoningEffort.None, Output = ReasoningOutput.None } });
        Assert.AreEqual("max", max.OutputConfig!.Effort?.Raw());
        Assert.IsTrue(max.Thinking!.TryPickAdaptive(out ThinkingConfigAdaptive? adaptive));
        Assert.AreEqual("omitted", adaptive!.Display?.Raw());
        foreach (ReasoningOutput output in new[] { ReasoningOutput.Summary, ReasoningOutput.Full })
        {
            MessageCreateParams visible = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeSonnet55,
                new() { Reasoning = new() { Output = output } });
            Assert.IsTrue(visible.Thinking!.TryPickAdaptive(out adaptive));
            Assert.AreEqual("summarized", adaptive!.Display?.Raw());
            Assert.IsNull(visible.OutputConfig);
        }
        MessageCreateParams off = AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeHaiku55,
            new() { Reasoning = new() { Effort = ReasoningEffort.None } });
        Assert.IsTrue(off.Thinking!.TryPickDisabled(out _));
        // Hiding output alone must not enable thinking on an optional model.
        Assert.IsNull(AnthropicConverter.ToMessageCreateParams([], ModelRegistry.Anthropic.ClaudeHaiku55,
            new() { Reasoning = new() { Output = ReasoningOutput.None } }).Thinking);
    }

    [TestMethod]
    public void GoogleOutputOnlyAndMinimalControlsDoNotInventEffort()
    {
        foreach (ReasoningOutput output in Enum.GetValues<ReasoningOutput>())
        {
            ThinkingConfig config = GoogleInteractionsConverter.CreateRequest(ModelRegistry.Google.Gemini4Argon, [],
                new() { Reasoning = new() { Output = output } }).Config.ThinkingConfig!;
            Assert.AreEqual(output != ReasoningOutput.None, config.IncludeThoughts);
            Assert.IsNull(config.ThinkingLevel);
        }
        IModelInfo minimal = ReasoningTestSupport.Model(new()
        {
            IsSupported = true, MinimalReasoning = true, SupportedEfforts = [ReasoningEffort.High]
        }, Provider.Google);
        ThinkingConfig minimum = GoogleInteractionsConverter.CreateRequest(minimal, [],
            new() { ReasoningEffortOverride = "minimal", Reasoning = new() { Effort = ReasoningEffort.None } }).Config.ThinkingConfig!;
        Assert.AreEqual(ThinkingLevel.Minimal, minimum.ThinkingLevel);
        IModelInfo optional = ReasoningTestSupport.Model(ReasoningCapabilities.Optional, Provider.Google);
        ThinkingConfig off = GoogleInteractionsConverter.CreateRequest(optional, [],
            new() { Reasoning = new() { Effort = ReasoningEffort.None, Output = ReasoningOutput.Full } }).Config.ThinkingConfig!;
        Assert.AreEqual(0, off.ThinkingBudget);
        Assert.AreEqual(false, off.IncludeThoughts);
    }

    [TestMethod]
    public void UnsupportedNativeAdapterOverridesFailBeforeHistoryEnumeration()
    {
        IModelInfo capabilities = ReasoningTestSupport.Model(new()
        {
            IsSupported = true, MinimalReasoning = true, MaxReasoning = true
        });
        Assert.ThrowsExactly<SimulacrumException>(() => GoogleInteractionsConverter.CreateRequest(capabilities, UnreadableHistory(), new() { ReasoningEffortOverride = "max" }));
        Assert.ThrowsExactly<SimulacrumException>(() => AnthropicConverter.ToMessageCreateParams(UnreadableHistory(), capabilities, new() { ReasoningEffortOverride = "minimal" }));
    }

    [TestMethod]
    public async Task BothRequestPathsValidateBeforeHistoryEnumerationForAllCloudClients()
    {
        using IChatClient responses = new OpenAIResponsesChatClient("test-key", ModelRegistry.OpenAI.Gpt54Mini);
        using IChatClient completions = new OpenAICompletionsChatClient("test-key", ModelRegistry.DeepSeek.DeepSeek4Flash);
        using IChatClient anthropic = new AnthropicMessagesChatClient("test-key", ModelRegistry.Anthropic.ClaudeSonnet55);
        using IChatClient google = new GoogleInteractionsChatClient("test-key", ModelRegistry.Google.Gemini4Argon);
        foreach (IChatClient client in new[] { responses, completions, anthropic, google })
        {
            ChatOptions options = new() { ReasoningEffortOverride = "invalid" };
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GetResponseAsync(UnreadableHistory(), options));
            await using IAsyncEnumerator<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(UnreadableHistory(), options).GetAsyncEnumerator();
            await Assert.ThrowsExactlyAsync<ArgumentException>(async () => { await stream.MoveNextAsync(); });
        }
    }

    [TestMethod]
    public void SuppressionPreservesSignedRawBlocksAndNormalContents()
    {
        object raw = new object();
        TextReasoningContent signed = new("secret") { ProtectedData = "signature", RawRepresentation = raw };
        TextContent answer = new("answer");
        List<AIContent> contents = [new TextReasoningContent("plain secret"), signed, answer];
        ReasoningOutputFilter.Apply(contents, false);
        Assert.AreEqual("secret", signed.Text);
        ReasoningOutputFilter.Apply(contents, true);
        Assert.HasCount(2, contents);
        Assert.AreEqual(string.Empty, signed.Text);
        Assert.AreEqual("signature", signed.ProtectedData);
        Assert.AreSame(raw, signed.RawRepresentation);
        Assert.AreSame(answer, contents[1]);
    }

    [TestMethod]
    public void ResponsesReplayRetainsOriginalHiddenReasoningItem()
    {
        const string raw = """{"type":"reasoning","id":"rs1","summary":[{"type":"summary_text","text":"secret"}],"encrypted_content":"encrypted"}""";
        ReasoningResponseItem item = ModelReaderWriter.Read<ReasoningResponseItem>(BinaryData.FromString(raw))!;
        List<AIContent> contents = OpenAIResponsesConverter.ToAIContent(item);
        ReasoningOutputFilter.Apply(contents, true);
        Assert.AreEqual(string.Empty, ((TextReasoningContent)contents.Single()).Text);
        Assert.AreEqual("encrypted", ((TextReasoningContent)contents.Single()).ProtectedData);
        JsonElement request = Serialize(OpenAIResponsesConverter.ToResponseCreationOptions([new(ChatRole.Assistant, contents)], null,
            ModelRegistry.OpenAI.Gpt61Sol));
        Assert.AreEqual("secret", request.GetProperty("input")[0].GetProperty("summary")[0].GetProperty("text").GetString());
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
