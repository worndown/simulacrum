using System.Security.Cryptography;
using System.Text;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Native protocols are enabled only for reviewed templates, independently of filenames.
/// Fingerprints use LF line endings. References and rendering fixtures live in
/// tests/LLama.Tests/Fixtures/tool-profiles; changing a template requires reviewing its branches.
/// </summary>
/// <param name="Id">The selected native or generic tool protocol identifier.</param>
/// <param name="TemplateHash">The SHA-256 fingerprint of the normalized chat template, or an empty string for generic JSON.</param>
internal sealed record LlamaToolProfile(string Id, string TemplateHash)
{
    internal const string TemplateKey = "llama.chat_template";
    internal const string ProfileKey = "llama.tool_profile";

    private static readonly IReadOnlyDictionary<string, string> Templates = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["57f1fd00f0013a2be96aa79b857391f27e23df5b5f847072b524c897e24d0361"] = "qwen-json",
        ["7f0e529032c25183bcd66c7f238da2d377f43be754a94e2725a58c4e16d2ed67"] = "qwen-xml",
        ["c3cf9e34abf4f9e36c2d72165aa9c132d3e2a725b6c2586aaa3a8af9d7a81041"] = "qwen-xml",
        ["5816fce10444e03c2e9ee1ef8a4a1ea61ae7e69e438613f3b17b69d0426223a4"] = "llama3-json",
        ["e10ca381b1ccc5cf9db52e371f3b6651576caee0a630b452e2816b2d404d4b65"] = "llama3-json",
        ["a4c9919cbbd4acdd51ccffe22da049264b1b73e59055fa58811a99efbd7c8146"] = "gpt-oss-harmony"
    };

    /// <summary>
    /// Gets whether the selected protocol uses a reviewed native template.
    /// </summary>
    internal bool IsNative => this.Id != "generic-json";

    /// <summary>
    /// Gets whether the selected protocol supports multiple function calls in one response.
    /// </summary>
    internal bool SupportsMultiple => this.Id is "generic-json" or "qwen-json" or "qwen-xml";

    /// <summary>
    /// Gets whether the reviewed Qwen template preserves assistant thinking in tool history.
    /// </summary>
    internal bool PreserveQwenThinking => this.TemplateHash == "c3cf9e34abf4f9e36c2d72165aa9c132d3e2a725b6c2586aaa3a8af9d7a81041";

    /// <summary>
    /// Selects a tool profile by configured mode, architecture, and normalized chat-template fingerprint.
    /// </summary>
    internal static LlamaToolProfile? Select(string selection, IReadOnlyDictionary<string, string> metadata)
    {
        if (selection == "none")
        {
            return null;
        }

        if (selection == "generic-json")
        {
            return new LlamaToolProfile(selection, string.Empty);
        }

        if (selection is not ("auto" or "qwen-json" or "qwen-xml" or "llama3-json" or "gpt-oss-harmony"))
        {
            throw new InvalidOperationException($"toolProfile '{selection}' is unknown or not implemented. Available values: auto, none, generic-json, qwen-json, qwen-xml, llama3-json, gpt-oss-harmony.");
        }

        string template = metadata.GetValueOrDefault("tokenizer.chat_template") ?? string.Empty;
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(template.Replace("\r\n", "\n"))));
        string architecture = metadata.GetValueOrDefault("general.architecture") ?? string.Empty;
        LlamaToolProfile? detected = Templates.TryGetValue(hash, out string? id) && (id switch
        {
            "qwen-json" or "qwen-xml" => architecture.StartsWith("qwen", StringComparison.Ordinal),
            "llama3-json" => architecture == "llama",
            "gpt-oss-harmony" => architecture == "gpt-oss",
            _ => false
        })
            ? new LlamaToolProfile(id, hash)
            : null;
        if (selection != "auto" && detected?.Id != selection)
        {
            throw new InvalidOperationException($"toolProfile '{selection}' has no implemented compatibility match for architecture '{architecture}' and chat-template SHA-256 '{hash}'. Use auto to leave unsupported templates unadvertised, or explicitly opt in to generic-json.");
        }

        return detected;
    }

    /// <summary>
    /// Selects the model's tool profile from its stored options, architecture, and chat template.
    /// </summary>
    internal static LlamaToolProfile? Get(IModelInfo model)
    {
        string selection = (model.Properties?.GetValueOrDefault("llama.options") as LLamaModelOptions)?.ToolProfile ?? "auto";
        return Select(selection, new Dictionary<string, string>
        {
            ["general.architecture"] = LlamaConverter.GetArchitecture(model),
            ["tokenizer.chat_template"] = model.Properties?.GetValueOrDefault(TemplateKey) as string ?? string.Empty
        });
    }
}