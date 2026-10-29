using LLama.Common;
using LLama.Native;
using Simulacrum.AI;
using Simulacrum.AI.Providers;

namespace Llama.Tests;

internal static class LlamaTestSupport
{
    public static IModelInfo Model(string? architecture = null) => new ModelInfo(
        Provider.LLama, "test-model", "Test Model", 4096, 4096,
        Features.None, Modalities.Text, Modalities.Text, HostedTools.None,
        architecture is null ? null : new Dictionary<string, object> { ["arch"] = architecture });

    public static ChatHistory History() => new([new ChatHistory.Message(AuthorRole.User, "Hello")]);
}

internal sealed record ScriptedToken(string Text, bool IsEog = false);
internal sealed record Evaluation(int[] Tokens, int Position, bool LogitsLast);

internal sealed class ScriptedBackend : ILlamaGenerationBackend
{
    private int sampled;
    public int ContextSize { get; init; } = 4096;
    public int BatchSize { get; init; } = 32;
    public int PromptLength { get; init; } = 100;
    public string AssistantPrefix { get; init; } = string.Empty;
    public ScriptedToken[] Tokens { get; init; } = [new("Hello"), new("", true)];
    public List<Evaluation> Evaluations { get; } = [];
    public Action? OnDecode { get; init; }
    public Action? OnSample { get; init; }
    public Action? OnPerformance { get; init; }
    public Action? OnDispose { get; init; }
    public ChatHistory? FormattedHistory { get; private set; }
    public bool TimingsReset { get; private set; }
    public bool PerformanceRead { get; private set; }
    public bool Disposed { get; private set; }
    public int Samples => this.sampled;

    public LlamaPrompt FormatPrompt(ChatHistory history)
    {
        this.FormattedHistory = history;
        return new("prompt", this.AssistantPrefix);
    }

    public LLamaToken[] Tokenize(string prompt) => Enumerable.Range(1, this.PromptLength).Select(i => (LLamaToken)i).ToArray();

    public void Decode(ReadOnlySpan<LLamaToken> tokens, int position, bool logitsLast)
    {
        this.Evaluations.Add(new(tokens.ToArray().Select(t => (int)t).ToArray(), position, logitsLast));
        this.OnDecode?.Invoke();
    }

    public LLamaToken Sample()
    {
        if (this.sampled >= this.Tokens.Length)
            throw new InvalidOperationException("Generation sampled beyond the scripted tokens.");
        this.OnSample?.Invoke();
        return 10000 + this.sampled++;
    }

    public bool IsEndOfGeneration(LLamaToken token) => this.Tokens[(int)token - 10000].IsEog;
    public string ReadToken(LLamaToken token) => this.Tokens[(int)token - 10000].Text;
    public void ResetTimings() => this.TimingsReset = true;

    public LlamaPerformance GetPerformance()
    {
        Assert.IsFalse(this.Disposed);
        this.PerformanceRead = true;
        this.OnPerformance?.Invoke();
        // Deliberately unrelated to prompt/sample counts: usage must not use them.
        return new(TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(4), 999, 888);
    }

    public void Dispose()
    {
        this.Disposed = true;
        this.OnDispose?.Invoke();
    }
}

internal sealed class CallbackDisposable(Action action) : IDisposable
{
    public void Dispose() => action();
}
