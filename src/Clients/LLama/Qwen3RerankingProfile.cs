using System.Text.Json;
using System.Text.RegularExpressions;
using LLama.Native;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Text reranking with Qwen3 and Qwen3-VL exports with a two-class rank head, in metadata label order.
/// </summary>
internal sealed class Qwen3RerankingProfile : ILLamaRerankingProfile
{
    private readonly int positiveIndex;
    private readonly LLamaRerankTemplate template;

    internal Qwen3RerankingProfile(IRerankingModelInfo model, string path)
    {
        IReadOnlyDictionary<string, object>? metadata = model.Properties;
        string? architecture = metadata?.GetValueOrDefault("arch") as string;
        string identity = model.Id + " " + model.Name + " " + metadata?.GetValueOrDefault("general.name") + " " + metadata?.GetValueOrDefault("general.basename");
        string identityPattern = architecture == "qwen3vl"
            ? @"\bQwen3[\W_]+VL[\W_]+Rerank(?:er|ing)?\b"
            : @"\bQwen3[\W_]+Rerank(?:er|ing)?\b";
        if (architecture is not ("qwen3" or "qwen3vl") ||
            !Regex.IsMatch(identity, identityPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            throw new NotSupportedException("No implemented reranking profile matches this model. Qwen3 or Qwen3-VL reranker identity and matching qwen3 or qwen3vl architecture metadata are required.");
        }

        this.Architecture = architecture;
        if (metadata?.TryGetValue($"{architecture}.attention.causal", out object? causal) == true &&
            !string.Equals(causal?.ToString(), "true", StringComparison.OrdinalIgnoreCase) && causal?.ToString() != "1")
        {
            throw new NotSupportedException("The Qwen3 rank-head profile requires causal attention.");
        }

        string[]? labels = ReadLabels(metadata?.GetValueOrDefault($"{architecture}.classifier.output_labels"));
        if (labels is not { Length: 2 } || !labels.Contains("yes") || !labels.Contains("no"))
        {
            throw new NotSupportedException("The Qwen3 rank-head export requires exactly two classifier output labels: yes and no.");
        }

        this.positiveIndex = Array.IndexOf(labels, "yes");
        object? namedTemplate = metadata?.GetValueOrDefault("tokenizer.chat_template.rerank");
        if (namedTemplate is not null && namedTemplate is not string)
        {
            throw new NotSupportedException("The Qwen3 named rerank template must be a string.");
        }

        this.template = new LLamaRerankTemplate((string?)namedTemplate);
        IReadOnlyDictionary<string, IReadOnlyList<ulong>> tensors = GgufTensorDescriptorReader.Read(path);
        if (!tensors.TryGetValue("cls.output.weight", out IReadOnlyList<ulong>? head) || head.Count != 2 || head[1] != 2 || head[0] < 2)
        {
            throw new NotSupportedException("The Qwen3 export requires cls.output.weight with shape [hidden width, 2]; a vocabulary or hidden-state fallback is unsupported.");
        }

        this.HeadInputWidth = checked((int)head[0]);
    }

    internal string Architecture { get; }
    internal int HeadInputWidth { get; }
    public bool IsCausal => true;
    public int OutputWidth => 2;
    public RerankScoreKind ScoreKind => RerankScoreKind.Probability;

    public LLamaToken[] Prepare(ILLamaRerankingBackend backend, string query, string document, string? instruction)
    {
        // Match the model-author reference: prefix + tokenized body + suffix. Never tokenize each input separately.
        return
        [
            .. backend.Tokenize(LLamaRerankTemplate.Prefix),
            .. backend.Tokenize(this.template.Body(query, document, instruction)),
            .. backend.Tokenize(LLamaRerankTemplate.Suffix)
        ];
    }

    public float ReadScore(float[] output)
    {
        if (output.Length != this.OutputWidth || output.Any(value => !float.IsFinite(value) || value < 0 || value > 1) ||
            Math.Abs(output.Sum() - 1) > 0.0001f)
        {
            throw new InvalidOperationException("Qwen3 rank output must be a finite two-class probability vector summing to one.");
        }

        return output[this.positiveIndex];
    }

    private static string[]? ReadLabels(object? value)
    {
        if (value is IEnumerable<string> labels)
        {
            return labels.ToArray();
        }

        if (value is string json)
        {
            try
            {
                return JsonSerializer.Deserialize<string[]>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }
}
