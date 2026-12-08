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