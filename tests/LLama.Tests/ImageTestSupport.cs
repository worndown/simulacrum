using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

internal sealed class ScriptedProjector : ILlamaProjector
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

internal sealed class ScriptedMediaBackend : ILlamaMediaBackend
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

    public ILlamaMediaEmbedding CreateEmbedding(ILlamaImage image)
    {
        this.Pixels.Add(image.RgbPixels.ToArray());
        this.OnEmbedding?.Invoke();
        return new Embedding(this, this.Pixels.Count);
    }

    public ILlamaMediaChunks Tokenize(string prompt, IReadOnlyList<ILlamaMediaEmbedding> embeddings)
    {
        this.Prompt = prompt;
        Assert.HasCount(this.Pixels.Count, embeddings);
        this.OnTokenize?.Invoke();
        return this.Chunks;
    }

    private sealed class Embedding(ScriptedMediaBackend owner, int index) : ILlamaMediaEmbedding
    {
        public void Dispose() => owner.Lifetime.Add($"embedding-{index}");
    }
}

internal sealed class ScriptedMediaChunks : ILlamaMediaChunks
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
    internal static LlamaPrompt Format(ChatHistory history) => new(string.Join("\n", history.Messages.Select(m => m.Content)), "assistant");

    internal static IModelInfo Model(LLamaInputOptions? input = null)
    {
        IModelInfo model = LlamaTestSupport.Model();
        model = new ModelInfo(model.Publisher, model.Id, model.Name, model.MaxTokens, model.ContextLength,
            model.Features, model.InputModality, model.OutputModality,
            new Dictionary<string, object> { ["llama.input_options"] = input ?? new LLamaInputOptions() });
        return LlamaModelCapabilities.VerifyImages(model, new ScriptedProjector());
    }

    internal static ChatMessage Message(params AIContent[] contents) => new(ChatRole.User, contents.ToList());
    internal static DataContent Image(byte value = 255, string name = "image.png") => new(new byte[] { value }, "IMAGE/PNG") { Name = name };
}