using System.Globalization;
using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Validates local execution metadata without constructing native SDK objects.
/// </summary>
internal static class LLamaExecutionValidation
{
    internal static void ValidateOperation(ModelInfo model, ModelOperations operation)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Supports(operation) != true)
        {
            throw new ArgumentException($"The model descriptor must advertise the {operation.ToString().ToLowerInvariant()} operation.", nameof(model));
        }
    }

    internal static void ValidateMetadata(ModelInfo model, ModelOperations operation)
    {
        if (model.Properties?.GetValueOrDefault("arch") is not string architecture || string.IsNullOrWhiteSpace(architecture))
        {
            throw new ArgumentException("Local execution requires nonblank architecture metadata ('arch').", nameof(model));
        }

        if (model.Properties.TryGetValue("llama.options", out object? configured))
        {
            if (configured is not LLamaModelOptions options)
            {
                throw new ArgumentException("llama.options must contain LLamaModelOptions.", nameof(model));
            }

            if (options.Operations is { } selected && selected != operation)
            {
                throw new ArgumentException($"LLamaModelOptions.Operations must match the selected {operation} operation.", nameof(model));
            }

            if (options.EmbeddingDimensions is <= 0)
            {
                throw new ArgumentException("LLamaModelOptions.EmbeddingDimensions must be positive.", nameof(model));
            }

            if (operation == ModelOperations.Embeddings && options.EmbeddingDimensions is { } dimensions &&
                dimensions != model.Embedding?.DefaultDimensions)
            {
                throw new ArgumentException("LLamaModelOptions.EmbeddingDimensions must match the descriptor's embedding width.", nameof(model));
            }
        }

        if (model.Properties.TryGetValue("llama.input_options", out object? input))
        {
            if (input is not LLamaInputOptions inputOptions)
            {
                throw new ArgumentException("llama.input_options must contain LLamaInputOptions.", nameof(model));
            }

            ValidateInputOptions(inputOptions);
        }

        if (operation == ModelOperations.Chat)
        {
            // Explicit tool profiles must match the descriptor before loading; native
            // verification selects the authoritative profile again from loaded metadata.
            _ = LLamaToolProfile.Get(model);
        }
        else if (operation == ModelOperations.Embeddings &&
                 model.Properties.TryGetValue($"{architecture}.pooling_type", out object? declared))
        {
            LLamaPoolingType pooling = declared switch
            {
                LLamaPoolingType value => value,
                int value => (LLamaPoolingType)value,
                string value when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => (LLamaPoolingType)parsed,
                _ => LLamaPoolingType.Unspecified
            };
            if (pooling is not (LLamaPoolingType.Mean or LLamaPoolingType.CLS or LLamaPoolingType.Last))
            {
                throw new NotSupportedException($"Declared GGUF pooling '{declared}' cannot produce a supported sequence embedding. Mean, CLS, or Last pooling is required.");
            }
        }

        // Absent pooling retains model-native defaults, which are verified with a
        // live context. An explicitly invalid declaration must fail before loading.
        LLamaProjector.ValidateOptions(model);
    }

    internal static void ValidateInputOptions(LLamaInputOptions input)
    {
        if (!Enum.IsDefined(input.PdfMode) ||
            input.MaxAttachmentBytes <= 0 ||
            input.MaxImages <= 0 ||
            input.MaxPdfPages <= 0 ||
            input.MaxImagePixels <= 0 ||
            input.PdfRenderDpi <= 0 ||
            input.PdfMaxEdgePixels <= 0)
        {
            throw new ArgumentException("LLaMA input limits must be positive and PdfMode must be a defined value.", nameof(input));
        }
    }
}
