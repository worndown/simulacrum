using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

internal sealed class ScriptedProjector : ILLamaProjector
{
    public Action? OnDispose { get; init; }
    public int DisposeCalls { get; private set; }
    public bool SupportsVision { get; init; } = true;
    public bool SupportsAudio { get; init; }

    public void Dispose()
    {
        this.DisposeCalls++;
        this.OnDispose?.Invoke();
    }
}

internal sealed class ScriptedMediaBackend : ILLamaMediaBackend
{
    public ScriptedMediaChunks Chunks { get; init; } = new();
    public List<string> Lifetime { get; } = [];
    public List<byte[]> Pixels { get; } = [];
    public Action? OnEmbedding { get; init; }
    public Action? OnTokenize { get; init; }
    public string? Prompt { get; private set; }
    public string Marker => "<media>";
    public bool ShouldAddBos { get; init; }
    public LLamaToken? Bos { get; init; } = (LLamaToken)1;

    public ILLamaMediaEmbedding CreateEmbedding(ILLamaImage image)
    {
        this.Pixels.Add(image.RgbPixels.ToArray());
        this.OnEmbedding?.Invoke();
        return new Embedding(this, this.Pixels.Count);
    }

    public ILLamaMediaChunks Tokenize(string prompt, IReadOnlyList<ILLamaMediaEmbedding> embeddings)
    {
        this.Prompt = prompt;
        Assert.HasCount(this.Pixels.Count, embeddings);
        this.OnTokenize?.Invoke();
        return this.Chunks;
    }

    private sealed class Embedding(ScriptedMediaBackend owner, int index) : ILLamaMediaEmbedding
    {
        public void Dispose() => owner.Lifetime.Add($"embedding-{index}");
    }
}

internal sealed class ScriptedMediaChunks : ILLamaMediaChunks
{
    public int[] PositionIncrements { get; init; } = [10, 2, 3];
    public Action<int>? OnEvaluate { get; init; }
    public Action? OnDispose { get; init; }
    public List<(int Index, int Position, bool LogitsLast)> Evaluations { get; } = [];
    public bool Disposed { get; private set; }
    public int TokenCount { get; init; } = 100;
    public int Count => this.PositionIncrements.Length;
    public LLamaToken? FirstToken { get; init; } = (LLamaToken)10;

    public int EvaluateChunk(int index, int position, bool logitsLast)
    {
        Assert.IsFalse(this.Disposed);
        this.Evaluations.Add((index, position, logitsLast));
        this.OnEvaluate?.Invoke(index);
        return position + this.PositionIncrements[index];
    }

    public void Dispose()
    {
        this.Disposed = true;
        this.OnDispose?.Invoke();
    }
}

internal static class ImageTestSupport
{
    internal static LLamaPrompt Format(ChatHistory history) => new(string.Join("\n", history.Messages.Select(m => m.Content)), "assistant");

    internal static ModelInfo Model(LLamaInputOptions? input = null)
    {
        ModelInfo model = LlamaTestSupport.Model();
        model = new ModelInfo(model.Id)
        {
            Publisher = model.Publisher,
            Name = model.Name,
            MaxOutputTokens = model.MaxOutputTokens,
            ContextLength = model.ContextLength!.Value,
            InputModality = model.InputModality,
            OutputModality = model.OutputModality,
            Properties = new Dictionary<string, object> { ["llama.input_options"] = input ?? new LLamaInputOptions() },
            Capabilities = new ModelCapabilities { Chat = true, Functions = model.Capabilities.Functions },
            Reasoning = ReasoningCapabilities.None
        };
        return LLamaModelCapabilities.VerifyImages(model, new ScriptedProjector());
    }

    internal static ChatMessage Message(params AIContent[] contents) => new(ChatRole.User, contents.ToList());
    internal static DataContent Image(byte value = 255, string name = "image.png") => new(new byte[] { value }, "IMAGE/PNG") { Name = name };
}