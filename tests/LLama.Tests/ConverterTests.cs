using System.Globalization;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ConverterTests
{
    [TestMethod]
    public void Instructions_CombineLeadingSystemMessagesWithoutMutation()
    {
        ChatMessage[] messages = [new(ChatRole.System, "system one"), new(ChatRole.System, "system two"), new(ChatRole.User, "question")];
        ChatHistory history = LLamaConverter.ToChatHistory(LlamaTestSupport.Model(), messages, new ChatOptions { Instructions = "instructions" });
        Assert.HasCount(2, history.Messages);
        Assert.AreEqual(AuthorRole.System, history.Messages[0].AuthorRole);
        Assert.AreEqual("instructions\n\nsystem one\n\nsystem two", history.Messages[0].Content);
        Assert.AreEqual("system one", messages[0].Text);
        Assert.AreEqual("question", history.Messages[1].Content);
    }

    [TestMethod]
    public void History_IsEnumeratedOnceAndPreservesRawAssistantContent()
    {
        int enumerations = 0;

        IEnumerable<ChatMessage> Messages()
        {
            if (++enumerations > 1)
            {
                throw new InvalidOperationException("Enumerated twice.");
            }

            yield return new ChatMessage(ChatRole.Assistant, "presented") { RawRepresentation = "<think>reason</think>answer" };
            yield return new ChatMessage(ChatRole.User, "question");
        }

        ChatHistory history = LLamaConverter.ToChatHistory(LlamaTestSupport.Model(), Messages());
        Assert.AreEqual(1, enumerations);
        Assert.AreEqual("<think>reason</think>answer", history.Messages[0].Content);
    }

    [TestMethod]
    public void InvalidHistoryAndNonTextContent_AreRejected()
    {
        IModelInfo model = LlamaTestSupport.Model();
        Assert.ThrowsExactly<ArgumentNullException>(() => LLamaConverter.ToChatHistory(model, null!));
        Assert.ThrowsExactly<ArgumentException>(() => LLamaConverter.ToChatHistory(model, []));
        Assert.ThrowsExactly<ArgumentException>(() => LLamaConverter.ToChatHistory(model, [new ChatMessage(ChatRole.Assistant, "answer")]));
        Assert.ThrowsExactly<ArgumentException>(() => LLamaConverter.ToChatHistory(model, [new ChatMessage(ChatRole.User, "question"), new ChatMessage(ChatRole.System, "late"), new ChatMessage(ChatRole.User, "again")]));
        Assert.ThrowsExactly<NotSupportedException>(() => LLamaConverter.ToChatHistory(model, [new ChatMessage(ChatRole.Tool, "result"), new ChatMessage(ChatRole.User, "question")]));
        Assert.ThrowsExactly<NotSupportedException>(() => LLamaConverter.ToChatHistory(model, [new ChatMessage(ChatRole.User, [new DataContent(new byte[] { 1 }, "image/png")])]));
    }

    [TestMethod]
    public void Sampling_UsesInvariantCultureAndIndependentPenalties()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using DefaultSamplingPipeline pipeline = LLamaConverter.CreateSamplingPipeline(new Dictionary<string, string>
            {
                ["general.sampling.temp"] = "0.65",
                ["general.sampling.top_p"] = "0.95",
                ["general.sampling.penalty_repeat"] = "1.1"
            }, new ChatOptions { PresencePenalty = 0.4f, FrequencyPenalty = -0.2f, Seed = 1234 });
            Assert.AreEqual(0.65f, pipeline.Temperature);
            Assert.AreEqual(0.95f, pipeline.TopP);
            Assert.AreEqual(1.1f, pipeline.RepeatPenalty);
            Assert.AreEqual(0.4f, pipeline.PresencePenalty);
            Assert.AreEqual(-0.2f, pipeline.FrequencyPenalty);
            Assert.AreEqual(1234u, pipeline.Seed);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [TestMethod]
    public void InvalidMetadata_FallsBackAndExplicitOptionsTakePrecedence()
    {
        Dictionary<string, string> metadata = new()
        {
            ["general.sampling.temp"] = "NaN",
            ["general.sampling.top_p"] = "1.5",
            ["general.sampling.top_k"] = "-1",
            ["general.sampling.min_p"] = "Infinity",
            ["general.sampling.penalty_repeat"] = "0"
        };
        using DefaultSamplingPipeline fallback = LLamaConverter.CreateSamplingPipeline(metadata);
        Assert.AreEqual(0.75f, fallback.Temperature);
        Assert.AreEqual(0.9f, fallback.TopP);
        Assert.AreEqual(40, fallback.TopK);
        Assert.AreEqual(0.1f, fallback.MinP);
        Assert.AreEqual(1f, fallback.RepeatPenalty);
        using DefaultSamplingPipeline overridden = LLamaConverter.CreateSamplingPipeline(metadata, new ChatOptions { Temperature = 0, TopP = 1, TopK = 0 });
        Assert.AreEqual(0f, overridden.Temperature);
        Assert.AreEqual(1f, overridden.TopP);
        Assert.AreEqual(0, overridden.TopK);
    }

    [TestMethod]
    public void InvalidSamplingOptionsAndEmptyStops_AreRejected()
    {
        ChatOptions[] invalid =
        [
            new() { Temperature = float.NaN }, new() { Temperature = -1 }, new() { TopP = float.PositiveInfinity },
            new() { TopP = 1.1f }, new() { TopK = -1 }, new() { MaxOutputTokens = -1 },
            new() { PresencePenalty = 2.1f }, new() { FrequencyPenalty = -2.1f }
        ];
        foreach (ChatOptions options in invalid)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => LLamaConverter.ValidateOptions(LlamaTestSupport.Model(), options));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => LLamaConverter.CreateSamplingPipeline(new Dictionary<string, string>(), options));
        }

        Assert.ThrowsExactly<ArgumentException>(() => LLamaConverter.ValidateOptions(LlamaTestSupport.Model(), new ChatOptions { StopSequences = [""] }));
        Assert.ThrowsExactly<ArgumentException>(() => LLamaConverter.ValidateOptions(LlamaTestSupport.Model(), new ChatOptions { StopSequences = [null!] }));
    }

    [TestMethod]
    [DataRow(-1L, uint.MaxValue)]
    [DataRow(4294967297L, 1u)]
    public void SamplingSeed_PreservesUncheckedConversion(long seed, uint expected)
    {
        using DefaultSamplingPipeline pipeline = LLamaConverter.CreateSamplingPipeline(new Dictionary<string, string>(), new ChatOptions { Seed = seed });
        Assert.AreEqual(expected, pipeline.Seed);
    }

    [TestMethod]
    public void UnsupportedOptions_AreRejectedAndExplicitTextIsAccepted()
    {
        ChatOptions[] unsupported =
        [
            new() { ResponseFormat = ChatResponseFormat.Json }, new() { Reasoning = new ReasoningOptions() },
            new() { ConversationId = "conversation" }, new() { ContinuationToken = ResponseContinuationToken.FromBytes(new byte[] { 1 }) },
            new() { AllowBackgroundResponses = true }, new() { ModelId = "other-model" },
            new() { ToolMode = ChatToolMode.RequireAny }, new() { AllowMultipleToolCalls = false },
            new() { AdditionalProperties = new AdditionalPropertiesDictionary { ["unknown"] = 1 } }
        ];
        foreach (ChatOptions options in unsupported)
        {
            Assert.ThrowsExactly<NotSupportedException>(() => LLamaConverter.ValidateOptions(LlamaTestSupport.Model(), options));
        }

        LLamaConverter.ValidateOptions(LlamaTestSupport.Model(), new ChatOptions { ResponseFormat = ChatResponseFormat.Text, ModelId = "test-model", MaxOutputTokens = 0 });
    }

    [TestMethod]
    public void Qwen_ParsesPromptPrefixAndTruncatedReasoning()
    {
        IModelInfo model = LlamaTestSupport.Model("qwen35");
        ChatMessage complete = LLamaConverter.ResponseToChatMessage("reason\n</think>\nanswer", model, "<|im_start|>assistant\n<think>\n");
        Assert.AreEqual("reason", complete.ReasoningText);
        Assert.AreEqual("answer", complete.Text);
        Assert.AreEqual("<think>\nreason\n</think>\nanswer", complete.RawRepresentation);
        ChatMessage truncated = LLamaConverter.ResponseToChatMessage("<think>still thinking", model);
        Assert.AreEqual("still thinking", truncated.ReasoningText);
        Assert.AreEqual(string.Empty, truncated.Text);
    }

    [TestMethod]
    public void Gpt_ParsesPromptPrefixAndChannelsWithoutLeakingMarkers()
    {
        ChatMessage response = LLamaConverter.ResponseToChatMessage(
            "reason<|end|><|start|>assistant<|channel|>final<|message|>answer",
            LlamaTestSupport.Model("gpt-oss"), "<|start|>assistant<|channel|>analysis<|message|>");
        Assert.AreEqual("reason", response.ReasoningText);
        Assert.AreEqual("answer", response.Text);
        Assert.IsTrue(((string)response.RawRepresentation!).StartsWith("<|start|>assistant", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Gpt_ParsesTruncatedAnalysisAndDirectFinalChannels()
    {
        IModelInfo model = LlamaTestSupport.Model("gpt-oss");
        ChatMessage analysis = LLamaConverter.ResponseToChatMessage("<|channel|>analysis<|message|>thinking", model);
        Assert.AreEqual("thinking", analysis.ReasoningText);
        Assert.AreEqual(string.Empty, analysis.Text);
        ChatMessage final = LLamaConverter.ResponseToChatMessage("<|channel|>final<|message|>answer", model);
        Assert.AreEqual("answer", final.Text);
    }

    [TestMethod]
    public void UnknownArchitectureAndChannels_PreserveRawText()
    {
        const string raw = "User: Alice\nAssistant: Bob";
        Assert.AreEqual(raw, LLamaConverter.ResponseToChatMessage(raw, LlamaTestSupport.Model()).Text);
        const string unknown = "<|start|>assistant<|channel|>commentary<|message|>text";
        Assert.AreEqual(unknown, LLamaConverter.ResponseToChatMessage(unknown, LlamaTestSupport.Model("gpt-oss")).Text);
    }

    [TestMethod]
    public void EmptyGeneration_DoesNotReturnPromptFraming()
    {
        Assert.AreEqual(string.Empty, LLamaConverter.ResponseToChatMessage("", LlamaTestSupport.Model("gpt-oss"), "<|start|>assistant").Text);
        Assert.AreEqual(string.Empty, LLamaConverter.ResponseToChatMessage("", LlamaTestSupport.Model("qwen35"), "<think>\n").Text);
    }

    [TestMethod]
    public void TruncatedGptChannelHeader_DoesNotBecomeFinalText()
    {
        ChatMessage response = LLamaConverter.ResponseToChatMessage("<|channel|>analysis", LlamaTestSupport.Model("gpt-oss"), "<|start|>assistant");
        Assert.AreEqual(string.Empty, response.Text);
        Assert.AreEqual("<|start|>assistant<|channel|>analysis", response.RawRepresentation);
    }

    [TestMethod]
    public void GptReplay_ClosesTruncatedFramesAndPreservesTerminator()
    {
        const string template = "prefix<|start|>assistant<|message|>placeholder<|return|>suffix";
        string analysis = "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>fin";
        Assert.AreEqual("prefix<|start|>assistant<|channel|>analysis<|message|>reason<|return|>suffix",
            LLamaNativeGenerationBackend.RestoreGptFrames(template, [("placeholder", analysis)]));
        Assert.AreEqual("prefix<|start|>assistant<|message|><|return|>suffix",
            LLamaNativeGenerationBackend.RestoreGptFrames(template, [("placeholder", "<|start|>assistant<|channel|>analysis")]));
    }
}