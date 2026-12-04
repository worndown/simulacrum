using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

internal static class LlamaTestSupport
{
    public static IModelInfo Model(string? architecture = null) => new ModelInfo(
        ModelPublishers.Unknown, "test-model", "Test Model", 4096, 4096,
        Features.None, Modalities.Text, Modalities.Text,
        architecture is null ? null : new Dictionary<string, object> { ["arch"] = architecture });

    public static LlamaRequest Request() => LlamaRequest.Create(Model(), [new ChatMessage(ChatRole.User, "Hello")]);

    public static async Task<ChatResponse> GetResponseAsync(
        IChatClient client, bool streaming, CancellationToken cancellationToken = default)
    {
        ChatMessage[] messages = [new(ChatRole.User, "question")];
        if (!streaming)
        {
            return await client.GetResponseAsync(messages, cancellationToken: cancellationToken);
        }

        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, cancellationToken: cancellationToken))
        {
            updates.Add(update);
        }

        return updates.ToChatResponseWithRawRepresentation();
    }
}

internal sealed record ScriptedToken(string Text, bool IsEog = false);

internal sealed record Evaluation(int[] Tokens, int Position, bool LogitsLast);

internal sealed class ScriptedBackend : ILlamaGenerationBackend
{
    private int sampled;
    public int PromptLength { get; init; } = 100;
    public string AssistantPrefix { get; init; } = string.Empty;
    public ScriptedToken[] Tokens { get; init; } = [new("Hello"), new("", true)];
    public List<Evaluation> Evaluations { get; } = [];
    public Action? OnDecode { get; init; }
    public Action? OnPrepare { get; init; }
    public Action? OnFormat { get; init; }
    public Action? OnTokenize { get; init; }
    public Action? OnRead { get; init; }
    public Action? OnResetTimings { get; init; }
    public Action? OnSample { get; init; }
    public Action? OnPerformance { get; init; }
    public Action? OnDispose { get; init; }
    public ChatHistory? FormattedHistory { get; private set; }
    public Func<ChatHistory, LlamaPrompt>? PromptFormatter { get; init; }
    public Func<string, LLamaToken[]>? PromptTokenizer { get; init; }
    public string? TokenizedPrompt { get; private set; }
    public bool TimingsReset { get; private set; }
    public bool PerformanceRead { get; private set; }
    public bool Disposed { get; private set; }
    public int Samples => this.sampled;
    public Func<LlamaRequest, CancellationToken, ILlamaPreparedPrompt>? PromptFactory { get; init; }
    public LlamaRequest? PreparedRequest { get; private set; }
    public ILlamaPreparedPrompt? PreparedPrompt { get; private set; }
    public int ContextSize { get; init; } = 4096;
    public int BatchSize { get; init; } = 32;

    public ILlamaPreparedPrompt PreparePrompt(LlamaRequest request, CancellationToken cancellationToken)
    {
        this.PreparedRequest = request;
        this.OnPrepare?.Invoke();
        return this.PreparedPrompt = this.PromptFactory is null
            ? LlamaTextPreparedPrompt.Create(this, request, cancellationToken)
            : this.PromptFactory(request, cancellationToken);
    }

    public LlamaPrompt FormatPrompt(ChatHistory history)
    {
        this.FormattedHistory = history;
        this.OnFormat?.Invoke();
        return this.PromptFormatter?.Invoke(history) ?? new LlamaPrompt("prompt", this.AssistantPrefix);
    }

    public LLamaToken[] Tokenize(string prompt)
    {
        this.OnTokenize?.Invoke();
        this.TokenizedPrompt = prompt;
        return this.PromptTokenizer?.Invoke(prompt) ?? Enumerable.Range(1, this.PromptLength).Select(i => (LLamaToken)i).ToArray();
    }

    public void Decode(ReadOnlySpan<LLamaToken> tokens, int position, bool logitsLast)
    {
        this.Evaluations.Add(new Evaluation(tokens.ToArray().Select(t => (int)t).ToArray(), position, logitsLast));
        this.OnDecode?.Invoke();
    }

    public LLamaToken Sample()
    {
        if (this.sampled >= this.Tokens.Length)
        {
            throw new InvalidOperationException("Generation sampled beyond the scripted tokens.");
        }

        this.OnSample?.Invoke();
        return 10000 + this.sampled++;
    }

    public bool IsEndOfGeneration(LLamaToken token) => this.Tokens[(int)token - 10000].IsEog;

    public string ReadToken(LLamaToken token)
    {
        this.OnRead?.Invoke();
        return this.Tokens[(int)token - 10000].Text;
    }

    public void ResetTimings()
    {
        this.TimingsReset = true;
        this.OnResetTimings?.Invoke();
    }

    public LlamaPerformance GetPerformance()
    {
        Assert.IsFalse(this.Disposed);
        this.PerformanceRead = true;
        this.OnPerformance?.Invoke();

        // Deliberately unrelated to prompt/sample counts: usage must not use them.
        return new LlamaPerformance(TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(4), 999, 888);
    }

    public void Dispose()
    {
        if (this.Disposed)
        {
            return;
        }

        this.Disposed = true;
        this.OnDispose?.Invoke();
    }
}

internal sealed class CallbackDisposable(Action action) : IDisposable
{
    public void Dispose() => action();
}