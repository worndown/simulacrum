using System.Collections.ObjectModel;
using System.Globalization;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Native checks collected after weights are loaded and the template renders successfully.
/// </summary>
/// <param name="Metadata">The metadata read from the loaded weights.</param>
/// <param name="ContextLength">The context capacity reported by the loaded model.</param>
/// <param name="HasEncoder">Whether the loaded model has an encoder.</param>
/// <param name="HasDecoder">Whether the loaded model has a decoder.</param>
/// <param name="IsDiffusion">Whether the loaded model uses diffusion.</param>
/// <param name="TemplateVerified">Whether the loaded model's chat template rendered successfully.</param>
internal sealed record LLamaLoadedModelChecks(
    IReadOnlyDictionary<string, string> Metadata,
    int ContextLength,
    bool HasEncoder,
    bool HasDecoder,
    bool IsDiffusion,
    bool TemplateVerified);

/// <summary>
/// Verifies loaded model capabilities and updates the model information and supporting evidence.
/// </summary>
internal static class LLamaModelCapabilities
{
    /// <summary>
    /// Determines whether metadata identifies an architecture with a positive text context length.
    /// </summary>
    internal static bool IsTextModel(IReadOnlyDictionary<string, string> metadata) =>
        metadata.TryGetValue("general.architecture", out string? arch) && !string.IsNullOrWhiteSpace(arch) &&
        ReadContextLength(metadata, arch) > 0;

    /// <summary>
    /// Reads an architecture's context length using invariant culture, returning zero when unavailable or invalid.
    /// </summary>
    internal static int ReadContextLength(IReadOnlyDictionary<string, string> metadata, string arch) =>
        metadata.TryGetValue($"{arch}.context_length", out string? value) &&
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int length)
            ? length
            : 0;

    /// <summary>
    /// Verifies decoder and template support and produces model information with runtime text and tool evidence.
    /// </summary>
    internal static IModelInfo VerifyText(IModelInfo discovery, LLamaLoadedModelChecks checks)
    {
        if (checks.HasEncoder || !checks.HasDecoder || checks.IsDiffusion)
        {
            throw new NotSupportedException("LLaMA chat requires an autoregressive decoder model without an encoder.");
        }

        if (!checks.TemplateVerified)
        {
            throw new NotSupportedException("The model's chat template is missing or cannot be rendered by LLamaSharp.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(checks.ContextLength);
        LLamaCapabilityReport report = GetReport(discovery) with
        {
            Text = new LLamaCapability(
                true,
                LLamaSupportState.Supported,
                LLamaVerificationStatus.Verified,
                [
                    .. GetReport(discovery).Text.Evidence,
                    new LLamaCapabilityEvidence(LLamaEvidenceSource.Runtime, "Loaded model has a decoder, no encoder or diffusion; its chat template rendered successfully.")
                ])
        };

        Dictionary<string, object> properties = discovery.Properties?.ToDictionary() ?? [];
        properties[LLamaToolProfile.TemplateKey] = checks.Metadata.GetValueOrDefault("tokenizer.chat_template") ?? string.Empty;
        string selection = (properties.GetValueOrDefault("llama.options") as LLamaModelOptions)?.ToolProfile ?? "auto";
        LLamaToolProfile? toolProfile = LLamaToolProfile.Select(selection, checks.Metadata);
        LLamaCapability functions = report.Functions;

        report = report with
        {
            Functions = new LLamaCapability(
                toolProfile is not null,
                toolProfile is { IsNative: true } ? LLamaSupportState.Supported : selection == "none" ? LLamaSupportState.Unsupported : LLamaSupportState.Unknown,
                toolProfile is { IsNative: true } ? LLamaVerificationStatus.Verified : LLamaVerificationStatus.Unverified,
                [
                    .. functions.Evidence,
                    new LLamaCapabilityEvidence(
                        LLamaEvidenceSource.Runtime,
                        toolProfile is { IsNative: true }
                            ? $"Loaded architecture/chat template matches reviewed {toolProfile.Id} protocol ({toolProfile.TemplateHash}); model tool-training quality remains unverified."
                            : "Loaded model has no selected native tool protocol; generic opt-in, if selected, does not verify tool-training quality.")
                ])
        };

        properties["llama.capabilities"] = report;
        properties.Remove(LLamaToolProfile.ProfileKey);
        if (toolProfile is not null)
        {
            properties[LLamaToolProfile.ProfileKey] = toolProfile.Id;
        }

        if (checks.Metadata.TryGetValue("general.architecture", out string? arch))
        {
            properties["arch"] = arch;
        }

        return new ModelInfo(
            discovery.Publisher,
            discovery.Id,
            discovery.Name,
            checks.ContextLength,
            checks.ContextLength,
            report.Functions.IsSupported
                ? discovery.Features | Features.Functions
                : discovery.Features & ~Features.Functions,
            Modalities.Text | (report.Pdf.IsSupported ? Modalities.Pdf : (Modalities)0),
            Modalities.Text,
            new ReadOnlyDictionary<string, object>(properties),
            discovery.Reasoning);
    }

    /// <summary>
    /// Retrieves the stored capability report or creates a default report when none is available.
    /// </summary>
    internal static LLamaCapabilityReport GetReport(IModelInfo model) =>
        model.Properties?.GetValueOrDefault("llama.capabilities") as LLamaCapabilityReport ?? new LLamaCapabilityReport(
            Capability(true, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unsupported, []),
            Capability(false, LLamaSupportState.Unknown, []));

    /// <summary>
    /// Updates image, PDF, and audio capabilities from the loaded projector and configured input options.
    /// </summary>
    internal static IModelInfo VerifyImages(IModelInfo model, ILLamaProjector? projector)
    {
        LLamaCapabilityReport report = VerifyProjector(GetReport(model), projector, acceptsImages: true) with
        {
            Pdf = PdfCapability(
                model.Properties?.GetValueOrDefault("llama.input_options") as LLamaInputOptions ?? new LLamaInputOptions(),
                projector is not null,
                LLamaVerificationStatus.Verified)
        };

        Dictionary<string, object> properties = model.Properties?.ToDictionary() ?? [];
        properties["llama.capabilities"] = report;
        return new ModelInfo(model.Publisher, model.Id, model.Name, model.ContextLength, model.MaxTokens,
            model.Features, Modalities.Text | (projector is null ? (Modalities)0 : Modalities.Image) |
                            (report.Pdf.IsSupported ? Modalities.Pdf : (Modalities)0),
            model.OutputModality, new ReadOnlyDictionary<string, object>(properties), model.Reasoning);
    }

    /// <summary>
    /// Records native projector support in the embedding generator's model snapshot.
    /// </summary>
    internal static IEmbeddingModelInfo VerifyEmbeddingProjector(IEmbeddingModelInfo model, ILLamaProjector projector)
    {
        Dictionary<string, object> properties = model.Properties?.ToDictionary() ?? [];
        properties["llama.capabilities"] = VerifyProjector(GetReport(model), projector, acceptsImages: false);
        return new EmbeddingModelInfo(model.Publisher, model.Id, model.Name, model.ContextLength, model.DefaultDimensions,
            model.SupportsDimensionReduction, properties);
    }

    /// <summary>
    /// Reports the dimension reduction available through the local embedding generator.
    /// </summary>
    internal static IEmbeddingModelInfo WithEmbeddingDimensionReduction(IEmbeddingModelInfo model)
    {
        bool supportsDimensionReduction = model.DefaultDimensions > LLamaEmbeddingGenerator.MinimumDimensions;
        return model.SupportsDimensionReduction == supportsDimensionReduction
            ? model
            : new EmbeddingModelInfo(model.Publisher, model.Id, model.Name, model.ContextLength, model.DefaultDimensions,
                supportsDimensionReduction, model.Properties);
    }

    private static LLamaCapabilityReport VerifyProjector(LLamaCapabilityReport existing, ILLamaProjector? projector, bool acceptsImages)
    {
        if (projector is not null && !projector.SupportsVision)
        {
            throw new NotSupportedException("The loaded projector does not support vision.");
        }

        return existing with
        {
            Image = new LLamaCapability(
                acceptsImages && projector is not null,
                projector is null ? LLamaSupportState.Unsupported : LLamaSupportState.Supported,
                LLamaVerificationStatus.Verified,
                [
                    .. existing.Image.Evidence,
                    new LLamaCapabilityEvidence(
                        LLamaEvidenceSource.Runtime,
                        projector is null
                            ? "No vision projector loaded; this client accepts text input."
                            : "Matching model/projector pair loaded successfully; MtmdWeights.SupportsVision=true.")
                ]),
            Audio = projector is null
                ? existing.Audio
                : new LLamaCapability(
                    false,
                    projector.SupportsAudio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported,
                    LLamaVerificationStatus.Verified,
                    [
                        .. existing.Audio.Evidence,
                        new LLamaCapabilityEvidence(
                            LLamaEvidenceSource.Runtime,
                            $"MtmdWeights.SupportsAudio={projector.SupportsAudio}; audio preprocessing is unavailable.")
                    ])
        };
    }

    /// <summary>
    /// Creates an unverified capability with its availability, support state, and evidence.
    /// </summary>
    private static LLamaCapability Capability(bool available, LLamaSupportState support, IEnumerable<LLamaCapabilityEvidence> evidence) =>
        new(available, support, LLamaVerificationStatus.Unverified, evidence);

    /// <summary>
    /// Determines PDF availability from the selected processing mode and vision support.
    /// </summary>
    private static LLamaCapability PdfCapability(LLamaInputOptions input, bool vision, LLamaVerificationStatus verification)
    {
        PdfMode mode = input.PdfMode == PdfMode.Auto ? (vision ? PdfMode.TextAndImages : PdfMode.TextOnly) : input.PdfMode;
        bool supported = mode == PdfMode.TextOnly || vision;
        return new LLamaCapability(
            supported,
            supported ? LLamaSupportState.Supported : LLamaSupportState.Unsupported,
            verification,
            [
                new LLamaCapabilityEvidence(
                    LLamaEvidenceSource.Provider,
                    $"Provider PDF preprocessing: {mode} (configured mode: {input.PdfMode}). " +
                    (mode == PdfMode.TextOnly
                        ? "Selected pages require extractable text; scanned/blank pages require vision."
                        : "Extracted text and rendered selected pages; a verified vision projector is required.") +
                    " PDFs have no native model capability.")
            ]);
    }
}
