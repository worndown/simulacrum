namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// The reviewed Qwen reference layout, with single-pass substitution and reference tokenization boundaries.
/// </summary>
internal sealed class LLamaRerankTemplate
{
    internal const string DefaultInstruction = "Given a web search query, retrieve relevant passages that answer the query";
    internal const string Prefix = "<|im_start|>system\nJudge whether the Document meets the requirements based on the Query and the Instruct provided. Note that the answer can only be \"yes\" or \"no\".<|im_end|>\n<|im_start|>user\n";
    internal const string Suffix = "<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n";
    private const string QueryDocument = "\n<Query>: {query}\n<Document>: {document}";
    private readonly string instruction;

    internal LLamaRerankTemplate(string? template)
    {
        if (template is null)
        {
            template = Reference;
        }

        string start = Prefix + "<Instruct>: ";
        string end = QueryDocument + Suffix;
        if (!template.StartsWith(start, StringComparison.Ordinal) || !template.EndsWith(end, StringComparison.Ordinal))
        {
            throw new NotSupportedException("Unsupported Qwen3 rerank template syntax or task-instruction placement; the Qwen reference layout is required.");
        }

        this.instruction = template[start.Length..^end.Length];
        if (string.IsNullOrWhiteSpace(this.instruction) || this.instruction.IndexOfAny(['{', '}', '\r', '\n']) >= 0)
        {
            throw new NotSupportedException("Unsupported Qwen3 rerank template task instruction.");
        }
    }

    internal static string Reference =>
        Prefix + "<Instruct>: " + DefaultInstruction + QueryDocument + Suffix;

    internal string Body(string query, string document, string? instruction) =>
        "<Instruct>: " + (instruction ?? this.instruction) + "\n<Query>: " + query + "\n<Document>: " + document;

    internal string Render(string query, string document, string? instruction) =>
        Prefix + this.Body(query, document, instruction) + Suffix;
}