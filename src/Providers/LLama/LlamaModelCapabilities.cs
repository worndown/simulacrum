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
        imageEvidence.Add(new(LLamaEvidenceSource.Provider, "Image input is not implemented; no projector is loaded."));

        LLamaSupportState audioSupport = LLamaSupportState.Unknown;
        List<LLamaCapabilityEvidence> audioEvidence = [];
        if (projector?.Metadata.TryGetValue("clip.has_audio_encoder", out string? audio) == true && bool.TryParse(audio, out bool hasAudio))
        {
            audioSupport = hasAudio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported;
            audioEvidence.Add(new(LLamaEvidenceSource.Metadata, $"clip.has_audio_encoder={hasAudio}."));
        }
        audioEvidence.Add(new(LLamaEvidenceSource.Provider, "Audio input is not implemented."));

        bool hasTemplate = metadata.GetValueOrDefault("tokenizer.chat_template") is { Length: > 0 };
        LLamaCapabilityReport report = new(
            Capability(true, hasTemplate ? LLamaSupportState.Supported : LLamaSupportState.Unknown,
                [new(LLamaEvidenceSource.Metadata, $"Architecture '{arch}', context length {contextLength}; " +
                    (hasTemplate ? "chat template present. Decoder and template compatibility require native verification." : "chat template absent; native compatibility is unverified."))]),
            Capability(false, imageSupport, imageEvidence),
            Capability(false, audioSupport, audioEvidence),
            Capability(false, LLamaSupportState.Unsupported,
                [new(LLamaEvidenceSource.Provider, $"PDF preprocessing is not implemented (configured mode: {input.PdfMode}); PDFs have no native model capability.")]),
            Capability(false, configuration.Options.ToolProfile == "none" ? LLamaSupportState.Unsupported : LLamaSupportState.Unknown,
                [new(LLamaEvidenceSource.Configuration, $"Tool profile '{configuration.Options.ToolProfile}' selected by {configuration.ToolSource}."),
                 new(LLamaEvidenceSource.Provider, "Function calling is not implemented; template keywords and profile selection do not verify tool-training quality.")])
        );
        Dictionary<string, object> properties = new()
        {
            ["arch"] = arch, ["path"] = model.Path, [ReportKey] = report,
            [OptionsKey] = configuration.Options, ["llama.input_options"] = input
        };
        return new ModelInfo(Provider.LLama, id, $"{name} : {label}", contextLength, contextLength,
            Features.None, Modalities.Text, Modalities.Text, HostedTools.None,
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
        properties[ReportKey] = report;
        if (checks.Metadata.TryGetValue("general.architecture", out string? arch)) properties["arch"] = arch;
        return new ModelInfo(Provider.LLama, discovery.Id, discovery.Name, checks.ContextLength, checks.ContextLength,
            Features.None, Modalities.Text, Modalities.Text, HostedTools.None,
            new ReadOnlyDictionary<string, object>(properties), discovery.Reasoning);
    }

    internal static LLamaCapabilityReport GetReport(IModelInfo model) =>
        model.Properties?.GetValueOrDefault(ReportKey) as LLamaCapabilityReport ?? new(
            Capability(true, LLamaSupportState.Unknown, []), Capability(false, LLamaSupportState.Unknown, []),
            Capability(false, LLamaSupportState.Unknown, []), Capability(false, LLamaSupportState.Unsupported, []),
            Capability(false, LLamaSupportState.Unknown, []));

    private static LLamaCapability Capability(bool available, LLamaSupportState support, IEnumerable<LLamaCapabilityEvidence> evidence) =>
        new(available, support, LLamaVerificationStatus.Unverified, evidence);
}
