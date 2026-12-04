using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class NativeTokenizationTests
{
    [TestMethod]
    public void GptAssistantHistory_DoesNotNestMessageFrames()
    {
        using LLamaWeights weights = Util.LoadVocabulary("gpt-oss-20b-BF16");
        using LlamaNativeGenerationBackend backend = new(weights, new ModelParams(""), new DefaultSamplingPipeline(), true);
        const string raw = "<|start|>assistant<|channel|>analysis<|message|>reason<|end|><|start|>assistant<|channel|>final<|message|>answer";
        ChatMessage assistant = LlamaConverter.ResponseToChatMessage(raw, LlamaTestSupport.Model("gpt-oss"));
        ChatHistory history = LlamaConverter.ToChatHistory(LlamaTestSupport.Model("gpt-oss"),
            [new ChatMessage(ChatRole.User, "question"), assistant, new ChatMessage(ChatRole.User, "next question")]);
        string prompt = backend.FormatPrompt(history).Text;
        Assert.IsFalse(prompt.Contains("<|message|><|start|>assistant", StringComparison.Ordinal), prompt);
        Assert.IsTrue(prompt.Contains(raw, StringComparison.Ordinal), prompt);
    }

    [TestMethod]
    public void UnicodePiecesAndEogTokens_UseRealVocabulary()
    {
        using LLamaWeights weights = Util.LoadVocabulary("Llama-3.2-3B-Instruct-BF16");
        const string text = "café 😊 中文 𓀀";
        LLamaToken[] tokens = weights.NativeHandle.Tokenize(text, false, false, Encoding.UTF8);
        StreamingTokenDecoder decoder = new(Encoding.UTF8, weights);
        StringBuilder decoded = new();
        bool bufferedBytes = false;
        foreach (LLamaToken token in tokens)
        {
            decoder.Add(token);
            string piece = decoder.Read();
            bufferedBytes |= piece.Length == 0;
            decoded.Append(piece);
        }

        Assert.AreEqual(text, decoded.ToString());
        Assert.IsTrue(bufferedBytes, "The fixture should exercise UTF-8 characters split across tokens.");
        Assert.IsTrue(weights.Vocab.EOS!.Value.IsEndOfGeneration(weights.Vocab));
        LLamaToken endOfTurn = weights.NativeHandle.Tokenize("<|eot_id|>", false, true, Encoding.UTF8).Single();
        Assert.IsTrue(endOfTurn.IsEndOfGeneration(weights.Vocab));

        LLamaToken[] prompt = weights.NativeHandle.Tokenize("<|begin_of_text|>Hello", false, true, Encoding.UTF8);
        LLamaToken[] normalized = LlamaGeneration.NormalizePromptTokens(prompt, weights.Vocab.ShouldAddBOS, weights.Vocab.BOS);
        Assert.AreEqual(weights.Vocab.BOS!.Value, normalized[0]);
        Assert.AreEqual(1, normalized.Count(t => t == weights.Vocab.BOS.Value));
    }
}