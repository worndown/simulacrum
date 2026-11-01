using System.Collections.ObjectModel;
using System.Globalization;
using LLama.Native;

namespace Simulacrum.AI.Providers;

/// <summary>Native checks collected after weights are loaded and the template renders successfully.</summary>
internal sealed record LlamaLoadedModelChecks(
    IReadOnlyDictionary<string, string> Metadata, int ContextLength,
    bool HasEncoder, bool HasDecoder, bool IsDiffusion, bool TemplateVerified);

internal static class LlamaModelCapabilities
{
    internal const string ReportKey = "llama.capabilities";
    internal const string OptionsKey = "llama.options";

    internal static bool IsTextModel(IReadOnlyDictionary<string, string> metadata) =>
        metadata.TryGetValue("general.architecture", out string? arch) && !string.IsNullOrWhiteSpace(arch) &&
        ReadContextLength(metadata, arch) > 0;

    internal static int ReadContextLength(IReadOnlyDictionary<string, string> metadata, string arch) =>
        metadata.TryGetValue($"{arch}.context_length", out string? value) &&
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int length) ? length : 0;

    internal static IModelInfo Discover(GgufModelFile model, LlamaModelConfiguration configuration,
        LLamaInputOptions input)
    {
        IReadOnlyDictionary<string, string> metadata = model.Metadata;
        string arch = metadata["general.architecture"];
        int contextLength = ReadContextLength(metadata, arch);
        string id = Path.GetFileNameWithoutExtension(model.Path);
        string name = metadata.GetValueOrDefault("general.name") is { Length: > 0 } modelName ? modelName : id;
        LLamaFtype fileType = metadata.TryGetValue("general.file_type", out string? value) &&
            Enum.TryParse(value, true, out LLamaFtype parsed) ? parsed : LLamaFtype.GUESSED;
        string label = fileType.ToString();
        int prefix = label.IndexOf("MOSTLY_", StringComparison.OrdinalIgnoreCase);
        if (prefix >= 0) label = label[(prefix + "MOSTLY_".Length)..];

        List<LLamaCapabilityEvidence> imageEvidence = [];
        GgufModelFile? projector = configuration.Projector;
        LLamaSupportState imageSupport = LLamaSupportState.Unknown;
        if (projector is not null)
        {
            imageSupport = LLamaSupportState.Supported;
            imageEvidence.Add(new(LLamaEvidenceSource.Metadata, $"'{projector.Path}': clip.has_vision_encoder=true; model/projector compatibility is unverified."));
            imageEvidence.Add(new(LLamaEvidenceSource.Configuration, $"Projector selected by {configuration.ProjectorSource}."));
        }
        else imageEvidence.Add(new(LLamaEvidenceSource.Metadata, "No unambiguous vision projector selected; configure projectorPath to establish model evidence."));
        if (configuration.Options.EnableVision is { } enabled)
        {
            imageEvidence.Add(new(LLamaEvidenceSource.Configuration, $"enableVision={enabled} from {configuration.VisionSource}."));
            if (!enabled) imageSupport = LLamaSupportState.Unsupported;
        }
        bool imageAvailable = projector is not null && configuration.Options.EnableVision != false;
        imageEvidence.Add(new(LLamaEvidenceSource.Provider, "Image decoding and MTMD evaluation are available; client creation must verify the configured model/projector pair."));

        LLamaSupportState audioSupport = LLamaSupportState.Unknown;
        List<LLamaCapabilityEvidence> audioEvidence = [];
        if (projector?.Metadata.TryGetValue("clip.has_audio_encoder", out string? audio) == true && bool.TryParse(audio, out bool hasAudio))
        {
            audioSupport = hasAudio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported;
            audioEvidence.Add(new(LLamaEvidenceSource.Metadata, $"clip.has_audio_encoder={hasAudio}."));
        }
        audioEvidence.Add(new(LLamaEvidenceSource.Provider, "Audio input is not implemented."));

        bool hasTemplate = metadata.GetValueOrDefault("tokenizer.chat_template") is { Length: > 0 };
        LlamaToolProfile? toolProfile = LlamaToolProfile.Select(configuration.Options.ToolProfile!, metadata);
        LLamaCapabilityReport report = new(
            Capability(true, hasTemplate ? LLamaSupportState.Supported : LLamaSupportState.Unknown,
                [new(LLamaEvidenceSource.Metadata, $"Architecture '{arch}', context length {contextLength}; " +
                    (hasTemplate ? "chat template present. Decoder and template compatibility require native verification." : "chat template absent; native compatibility is unverified."))]),
            Capability(imageAvailable, imageSupport, imageEvidence),
            Capability(false, audioSupport, audioEvidence),
            PdfCapability(input, imageAvailable, LLamaVerificationStatus.Unverified),
            Capability(toolProfile is not null, configuration.Options.ToolProfile == "none" ? LLamaSupportState.Unsupported :
                toolProfile is { IsNative: true } ? LLamaSupportState.Supported : LLamaSupportState.Unknown,
                [new(LLamaEvidenceSource.Configuration, $"Tool profile '{configuration.Options.ToolProfile}' selected by {configuration.ToolSource}."),
                 new(LLamaEvidenceSource.Metadata, toolProfile is { IsNative: true } ? $"Reviewed {toolProfile.Id} chat-template SHA-256 '{toolProfile.TemplateHash}' with architecture '{arch}'; inferred protocol compatibility."
                    : "No reviewed native tool-template match."),
                 new(LLamaEvidenceSource.Provider, toolProfile is { IsNative: true } ? $"Native {toolProfile.Id} rendering, required-mode grammar and complete schema validation are available; model tool-training quality is unverified." : configuration.Options.ToolProfile == "generic-json"
                    ? "Opt-in generic-json protocol with grammar constraints and complete schema validation is available; model tool-training quality is unverified."
                    : "No implemented tool profile selected; template keywords do not verify tool-training quality.")])
        );
        Dictionary<string, object> properties = new()
        {
            ["arch"] = arch, ["path"] = model.Path, [ReportKey] = report,
            [OptionsKey] = configuration.Options, ["llama.input_options"] = input
        };
        properties[LlamaToolProfile.TemplateKey] = metadata.GetValueOrDefault("tokenizer.chat_template") ?? string.Empty;
        if (toolProfile is not null) properties[LlamaToolProfile.ProfileKey] = toolProfile.Id;
        return new ModelInfo(
            Provider.LLama,
            id,
            $"{name} : {label}",
            contextLength,
            contextLength,
            report.Functions.IsSupported ? Features.Functions : Features.None,
            Modalities.Text | (imageAvailable ? Modalities.Image : (Modalities)0) | (report.Pdf.IsSupported ? Modalities.Pdf : (Modalities)0),
            Modalities.Text,
            new ReadOnlyDictionary<string, object>(properties));
    }

    internal static IModelInfo VerifyText(IModelInfo discovery, LlamaLoadedModelChecks checks)
    {
        if (checks.HasEncoder || !checks.HasDecoder || checks.IsDiffusion)
            throw new NotSupportedException("LLaMA chat requires an autoregressive decoder model without an encoder.");
        if (!checks.TemplateVerified)
            throw new NotSupportedException("The model's chat template is missing or cannot be rendered by LLamaSharp.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(checks.ContextLength);
        LLamaCapabilityReport report = GetReport(discovery) with
        {
            Text = new(true, LLamaSupportState.Supported, LLamaVerificationStatus.Verified,
                [.. GetReport(discovery).Text.Evidence,
                 new(LLamaEvidenceSource.Runtime, "Loaded model has a decoder, no encoder or diffusion; its chat template rendered successfully.")])
        };
        Dictionary<string, object> properties = discovery.Properties?.ToDictionary() ?? [];
        properties[LlamaToolProfile.TemplateKey] = checks.Metadata.GetValueOrDefault("tokenizer.chat_template") ?? string.Empty;
        string selection = (properties.GetValueOrDefault(OptionsKey) as LLamaModelOptions)?.ToolProfile ?? "auto";
        LlamaToolProfile? toolProfile = LlamaToolProfile.Select(selection, checks.Metadata);
        LLamaCapability functions = report.Functions;
        report = report with { Functions = new(toolProfile is not null,
            toolProfile is { IsNative: true } ? LLamaSupportState.Supported : selection == "none" ? LLamaSupportState.Unsupported : LLamaSupportState.Unknown,
            toolProfile is { IsNative: true } ? LLamaVerificationStatus.Verified : LLamaVerificationStatus.Unverified,
            [.. functions.Evidence, new(LLamaEvidenceSource.Runtime, toolProfile is { IsNative: true }
                ? $"Loaded architecture/chat template matches reviewed {toolProfile.Id} protocol ({toolProfile.TemplateHash}); model tool-training quality remains unverified."
                : "Loaded model has no selected native tool protocol; generic opt-in, if selected, does not verify tool-training quality.")]) };
        properties[ReportKey] = report;
        properties.Remove(LlamaToolProfile.ProfileKey);
        if (toolProfile is not null) properties[LlamaToolProfile.ProfileKey] = toolProfile.Id;
        if (checks.Metadata.TryGetValue("general.architecture", out string? arch)) properties["arch"] = arch;
        return new ModelInfo(Provider.LLama, discovery.Id, discovery.Name, checks.ContextLength, checks.ContextLength,
            report.Functions.IsSupported ? discovery.Features | Features.Functions : discovery.Features & ~Features.Functions,
            Modalities.Text | (report.Pdf.IsSupported ? Modalities.Pdf : (Modalities)0), Modalities.Text,
            new ReadOnlyDictionary<string, object>(properties), discovery.Reasoning);
    }

    internal static LLamaCapabilityReport GetReport(IModelInfo model) =>
        model.Properties?.GetValueOrDefault(ReportKey) as LLamaCapabilityReport ?? new(
            Capability(true, LLamaSupportState.Unknown, []), Capability(false, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unknown, []), Capability(false, LLamaSupportState.Unsupported, []),
            Capability(false, LLamaSupportState.Unknown, []));

    internal static IModelInfo VerifyImages(IModelInfo model, ILlamaProjector? projector)
    {
        if (projector is not null && !projector.SupportsVision)
            throw new NotSupportedException("The loaded projector does not support vision.");
        LLamaCapabilityReport existing = GetReport(model);
        LLamaCapabilityReport report = existing with
        {
            Image = new(projector is not null, projector is null ? LLamaSupportState.Unsupported : LLamaSupportState.Supported,
                LLamaVerificationStatus.Verified,
                [.. existing.Image.Evidence, new(LLamaEvidenceSource.Runtime, projector is null
                    ? "No vision projector loaded; this client accepts text input."
                    : "Matching model/projector pair loaded successfully; MtmdWeights.SupportsVision=true.")]),
            Pdf = PdfCapability(model.Properties?.GetValueOrDefault("llama.input_options") as LLamaInputOptions ?? new(),
                projector is not null, LLamaVerificationStatus.Verified),
            Audio = projector is null ? existing.Audio : new(false,
                projector.SupportsAudio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported,
                LLamaVerificationStatus.Verified, [.. existing.Audio.Evidence,
                    new(LLamaEvidenceSource.Runtime, $"MtmdWeights.SupportsAudio={projector.SupportsAudio}; audio preprocessing is unavailable.")])
        };
        Dictionary<string, object> properties = model.Properties?.ToDictionary() ?? [];
        properties[ReportKey] = report;
        return new ModelInfo(Provider.LLama, model.Id, model.Name, model.ContextLength, model.MaxTokens,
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
        return new(supported, supported ? LLamaSupportState.Supported : LLamaSupportState.Unsupported, verification,
            [new(LLamaEvidenceSource.Provider, $"Provider PDF preprocessing: {mode} (configured mode: {input.PdfMode}). " +
                (mode == PdfMode.TextOnly ? "Selected pages require extractable text; scanned/blank pages require vision."
                    : "Extracted text and rendered selected pages; a verified vision projector is required.") +
                " PDFs have no native model capability.")]);
    }
}
