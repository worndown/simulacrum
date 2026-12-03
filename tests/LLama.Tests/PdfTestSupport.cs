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

    internal static IModelInfo Model(bool vision = false, LLamaInputOptions? input = null)
    {
        IModelInfo basic = LlamaTestSupport.Model();
        IModelInfo configured = new ModelInfo(basic.Publisher, basic.Id, basic.Name, basic.ContextLength, basic.MaxTokens,
            basic.Features, basic.InputModality, basic.OutputModality,
            new Dictionary<string, object> { ["llama.input_options"] = input ?? new LLamaInputOptions() });
        return LlamaModelCapabilities.VerifyImages(configured, vision ? new ScriptedProjector() : null);
    }

    internal static ScriptedBackend Backend(ILlamaPdfProcessor processor, ScriptedMediaBackend? media = null,
        ILlamaImageProcessor? images = null, int contextSize = 4096)
    {
        ScriptedBackend? backend = null;
        backend = new ScriptedBackend
        {
            ContextSize = contextSize, PromptFormatter = ImageTestSupport.Format,
            PromptFactory = (request, token) => request.HasPdfs
                ? LlamaPdfPreparedPrompt.Create(request, processor, Prepare, token)
                : Prepare(request, token)
        };

        ILlamaPreparedPrompt Prepare(LlamaRequest request, CancellationToken token) => request.HasImages
            ? LlamaImagePreparedPrompt.Create(backend!, media!, images ?? new ScriptedImageProcessor(), request, token)
            : LlamaTextPreparedPrompt.Create(backend!, request, token);

        return backend;
    }
}