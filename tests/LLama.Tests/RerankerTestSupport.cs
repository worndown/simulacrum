using LLama.Native;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

internal static class RerankerTestSupport
{
    internal static ModelInfo Model(int context = 4096, Dictionary<string, object>? properties = null) =>
        new ModelInfo("Qwen3-Reranker-test")
        {
            Publisher = ModelPublishers.Unknown,
            Name = "Qwen3 Reranker test",
            ContextLength = context,
            Properties = properties,
            Capabilities = new ModelCapabilities { Reranking = true, Functions = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Scalar,
            Reasoning = ReasoningCapabilities.None
        };

    internal static (LLamaRerankerClient Client, ScriptedRerankingBackend Backend) Client(
        ScriptedRerankingBackend? backend = null, ILLamaRerankingProfile? profile = null)
    {
        backend ??= new();
        return (new LLamaRerankerClient(Model(), backend, profile ?? new ScriptedRerankingProfile()), backend);
    }

    internal static string HeadFile(GgufTestFiles files, params ulong[] shape)
    {
        string path = Path.Combine(files.DirectoryPath, "head.gguf");
        using BinaryWriter writer = new(File.Create(path));
        writer.Write(0x46554747u);
        writer.Write(3u);
        writer.Write(1UL);
        writer.Write(0UL);
        GgufTestFiles.WriteString(writer, "cls.output.weight");
        writer.Write((uint)shape.Length);
        foreach (ulong width in shape) writer.Write(width);
        writer.Write(30u);
        writer.Write(0UL);
        // Deliberately no tensor data: profile validation must only inspect descriptors.
        return path;
    }

    internal static Qwen3RerankingProfile Qwen(GgufTestFiles files, string[]? labels = null, string? template = null)
    {
        string path = HeadFile(files, 1024, 2);
        return new Qwen3RerankingProfile(Model(properties: new()
        {
            ["path"] = path, ["arch"] = "qwen3",
            ["qwen3.classifier.output_labels"] = labels ?? ["yes", "no"],
            ["tokenizer.chat_template.rerank"] = template ?? LLamaRerankTemplate.Reference
        }), path);
    }
}

internal sealed class ScriptedRerankingProfile : ILLamaRerankingProfile
{
    public bool IsCausal { get; init; } = true;
    public int OutputWidth => 1;
    public RerankScoreKind ScoreKind { get; init; } = RerankScoreKind.Logit;
    public LLamaToken[] Prepare(ILLamaRerankingBackend backend, string query, string document, string? instruction) =>
        backend.Tokenize((instruction ?? "default") + ":" + query + ":" + document);
    public float ReadScore(float[] output) => output[0];
}

internal sealed record RerankEvaluation(ReadOnlyMemory<LLamaToken> Tokens, int Position, bool Final);

internal sealed class ScriptedRerankingBackend : ILLamaRerankingBackend
{
    public int ContextSize { get; init; } = 4096;
    public int BatchSize { get; init; } = 8;
    internal List<string> Prompts { get; } = [];
    internal List<LLamaToken[]> Prepared { get; } = [];
    internal List<RerankEvaluation> Evaluations { get; } = [];
    internal Func<string, LLamaToken[]> Tokenizer { get; init; } = _ => [(LLamaToken)1, (LLamaToken)2, (LLamaToken)3];
    internal Func<RerankEvaluation, Task>? OnEvaluate { get; init; }
    internal Action? OnRead { get; init; }
    internal Action? OnReset { get; init; }
    internal Action? OnDispose { get; init; }
    internal Queue<float[]> Outputs { get; } = new();
    internal int Resets { get; private set; }
    internal int Disposals { get; private set; }
    internal bool Disposed { get; private set; }
    internal int Reads { get; private set; }

    private void CheckAlive() => Assert.IsFalse(this.Disposed, "Backend accessed after disposal.");
    public LLamaToken[] Tokenize(string text)
    {
        this.CheckAlive();
        this.Prompts.Add(text);
        LLamaToken[] tokens = this.Tokenizer(text);
        this.Prepared.Add(tokens);
        return tokens;
    }
    public async Task EvaluateAsync(ReadOnlyMemory<LLamaToken> tokens, int position, bool final, CancellationToken cancellationToken)
    {
        this.CheckAlive();
        RerankEvaluation evaluation = new(tokens, position, final);
        this.Evaluations.Add(evaluation);
        if (this.OnEvaluate is not null) await this.OnEvaluate(evaluation);
        this.CheckAlive();
    }
    public float[] ReadOutput()
    {
        this.CheckAlive();
        this.Reads++;
        this.OnRead?.Invoke();
        return this.Outputs.Count == 0 ? [0.5f] : this.Outputs.Dequeue();
    }
    public void Reset()
    {
        this.CheckAlive();
        this.Resets++;
        this.OnReset?.Invoke();
    }
    public void Dispose()
    {
        this.Disposals++;
        this.Disposed = true;
        this.OnDispose?.Invoke();
    }
}
