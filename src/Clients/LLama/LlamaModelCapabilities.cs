using System.Collections.ObjectModel;
using System.Globalization;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Native checks collected after weights are loaded and the template renders successfully.
/// </summary>
internal sealed record LlamaLoadedModelChecks(
    IReadOnlyDictionary<string, string> Metadata, int ContextLength,
    bool HasEncoder, bool HasDecoder, bool IsDiffusion, bool TemplateVerified);

internal static class LlamaModelCapabilities
{
    internal static bool IsTextModel(IReadOnlyDictionary<string, string> metadata) =>
        metadata.TryGetValue("general.architecture", out string? arch) && !string.IsNullOrWhiteSpace(arch) &&
        ReadContextLength(metadata, arch) > 0;

    internal static int ReadContextLength(IReadOnlyDictionary<string, string> metadata, string arch) =>
        metadata.TryGetValue($"{arch}.context_length", out string? value) &&
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int length) ? length : 0;


    internal static IModelInfo VerifyText(IModelInfo discovery, LlamaLoadedModelChecks checks)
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
                [.. GetReport(discovery).Text.Evidence,
                    new LLamaCapabilityEvidence(LLamaEvidenceSource.Runtime, "Loaded model has a decoder, no encoder or diffusion; its chat template rendered successfully.")])
        };

        Dictionary<string, object> properties = discovery.Properties?.ToDictionary() ?? [];
        properties[LlamaToolProfile.TemplateKey] = checks.Metadata.GetValueOrDefault("tokenizer.chat_template") ?? string.Empty;
        string selection = (properties.GetValueOrDefault("llama.options") as LLamaModelOptions)?.ToolProfile ?? "auto";
        LlamaToolProfile? toolProfile = LlamaToolProfile.Select(selection, checks.Metadata);
        LLamaCapability functions = report.Functions;

        report = report with 
        {
            Functions = new LLamaCapability(
                toolProfile is not null,
                toolProfile is { IsNative: true } ? LLamaSupportState.Supported : selection == "none" ? LLamaSupportState.Unsupported : LLamaSupportState.Unknown,
                toolProfile is { IsNative: true } ? LLamaVerificationStatus.Verified : LLamaVerificationStatus.Unverified,
                [.. functions.Evidence,
                    new LLamaCapabilityEvidence(
                        LLamaEvidenceSource.Runtime,
                        toolProfile is { IsNative: true }
                            ? $"Loaded architecture/chat template matches reviewed {toolProfile.Id} protocol ({toolProfile.TemplateHash}); model tool-training quality remains unverified."
                            : "Loaded model has no selected native tool protocol; generic opt-in, if selected, does not verify tool-training quality.")])
        };

        properties["llama.capabilities"] = report;
        properties.Remove(LlamaToolProfile.ProfileKey);
        if (toolProfile is not null)
        {
            properties[LlamaToolProfile.ProfileKey] = toolProfile.Id;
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

    internal static LLamaCapabilityReport GetReport(IModelInfo model) =>
        model.Properties?.GetValueOrDefault("llama.capabilities") as LLamaCapabilityReport ?? new LLamaCapabilityReport(
            Capability(true, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unsupported, []),
            Capability(false, LLamaSupportState.Unknown, []));

    internal static IModelInfo VerifyImages(IModelInfo model, ILlamaProjector? projector)
    {
        if (projector is not null && !projector.SupportsVision)
        {
            throw new NotSupportedException("The loaded projector does not support vision.");
        }

        LLamaCapabilityReport existing = GetReport(model);
        LLamaCapabilityReport report = existing with
        {
            Image = new LLamaCapability(
                projector is not null,
                projector is null ? LLamaSupportState.Unsupported : LLamaSupportState.Supported,
                LLamaVerificationStatus.Verified,
                [.. existing.Image.Evidence,
                    new LLamaCapabilityEvidence(
                        LLamaEvidenceSource.Runtime,
                        projector is null
                            ? "No vision projector loaded; this client accepts text input."
                            : "Matching model/projector pair loaded successfully; MtmdWeights.SupportsVision=true.")]),
            Pdf = PdfCapability(
                model.Properties?.GetValueOrDefault("llama.input_options") as LLamaInputOptions ?? new LLamaInputOptions(),
                projector is not null,
                LLamaVerificationStatus.Verified),
            Audio = projector is null 
                ? existing.Audio 
                : new LLamaCapability(
                    false,
                    projector.SupportsAudio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported,
                    LLamaVerificationStatus.Verified,
                    [.. existing.Audio.Evidence,
                        new LLamaCapabilityEvidence(
                            LLamaEvidenceSource.Runtime,
                            $"MtmdWeights.SupportsAudio={projector.SupportsAudio}; audio preprocessing is unavailable.")])
        };

        Dictionary<string, object> properties = model.Properties?.ToDictionary() ?? [];
        properties["llama.capabilities"] = report;
        return new ModelInfo(model.Publisher, model.Id, model.Name, model.ContextLength, model.MaxTokens,
            model.Features, Modalities.Text | (projector is null ? (Modalities)0 : Modalities.Image) |
                (report.Pdf.IsSupported ? Modalities.Pdf : (Modalities)0),
            model.OutputModality, new ReadOnlyDictionary<string, object>(properties), model.Reasoning);
    }

    private static LLamaCapability Capability(bool available, LLamaSupportState support, IEnumerable<LLamaCapabilityEvidence> evidence) =>
        new(available, support, LLamaVerificationStatus.Unverified, evidence);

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
