using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.LLama.Tests;

internal static class PdfTestSupport
{
    internal static byte[] Fixture(string name = "pdf-pages.pdf") => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    internal static DataContent Pdf(object? pages = null, byte[]? bytes = null, string name = "report.pdf") => new(bytes ?? [42], "APPLICATION/PDF")
    {
        Name = name,
        AdditionalProperties = pages is null ? null : new AdditionalPropertiesDictionary { ["llama.pdf.pages"] = pages }
    };

    internal static ModelInfo Model(bool vision = false, LLamaInputOptions? input = null)
    {
        ModelInfo basic = LlamaTestSupport.Model();
        ModelInfo configured = new ModelInfo(basic.Id)
        {
            Publisher = basic.Publisher,
            Name = basic.Name,
            MaxOutputTokens = basic.ContextLength!.Value,
            ContextLength = basic.MaxOutputTokens,
            InputModality = basic.InputModality,
            OutputModality = basic.OutputModality,
            Properties = new Dictionary<string, object> { ["llama.input_options"] = input ?? new LLamaInputOptions() },
            Capabilities = new ModelCapabilities { Chat = true, Functions = basic.Capabilities.Functions },
            Reasoning = ReasoningCapabilities.None
        };
        return LLamaModelCapabilities.VerifyImages(configured, vision ? new ScriptedProjector() : null);
    }

    internal static ScriptedBackend Backend(ILLamaPdfProcessor processor, ScriptedMediaBackend? media = null,
        ILLamaImageProcessor? images = null, int contextSize = 4096)
    {
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            ContextSize = contextSize, PromptFormatter = ImageTestSupport.Format,
            PromptFactory = (request, token) => request.HasPdfs
                ? LLamaPdfPreparedPrompt.Create(request, processor, Prepare, token)
                : Prepare(request, token)
        };

        ILLamaPreparedPrompt Prepare(LLamaRequest request, CancellationToken token) => request.HasImages
            ? LLamaImagePreparedPrompt.Create(backend!, media!, images ?? new ScriptedImageProcessor(), request, token)
            : LLamaTextPreparedPrompt.Create(backend!, request, token);

        return backend;
    }
}