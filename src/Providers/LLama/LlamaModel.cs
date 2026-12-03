using Simulacrum.AI.Clients.LLama;
using System.Collections.ObjectModel;
using LLama.Native;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Builds local model information and capability evidence from GGUF metadata and resolved configuration.
    /// </summary>
    internal static class LlamaModel
    {
        /// <summary>
        /// Creates model information with metadata-based capability reports without loading native model weights.
        /// </summary>
        internal static IModelInfo Discover(
            GgufModelFile model,
            LlamaModelConfiguration configuration,
            LLamaInputOptions input)
        {
            IReadOnlyDictionary<string, string> metadata = model.Metadata;
            string arch = metadata["general.architecture"];
            int contextLength = LlamaModelCapabilities.ReadContextLength(metadata, arch);
            string id = Path.GetFileNameWithoutExtension(model.Path);
            string name = metadata.GetValueOrDefault("general.name") is { Length: > 0 } modelName ? modelName : id;
            LLamaFtype fileType = metadata.TryGetValue("general.file_type", out string? value) &&
                Enum.TryParse(value, true, out LLamaFtype parsed) 
                ? parsed
                : LLamaFtype.GUESSED;
            string label = fileType.ToString();
            int prefix = label.IndexOf("MOSTLY_", StringComparison.OrdinalIgnoreCase);
            if (prefix >= 0) label = label[(prefix + "MOSTLY_".Length)..];

            List<LLamaCapabilityEvidence> imageEvidence = [];
            GgufModelFile? projector = configuration.Projector;
            LLamaSupportState imageSupport = LLamaSupportState.Unknown;
            if (projector is not null)
            {
                imageSupport = LLamaSupportState.Supported;
                imageEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Metadata, $"'{projector.Path}': clip.has_vision_encoder=true; model/projector compatibility is unverified."));
                imageEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Configuration, $"Projector selected by {configuration.ProjectorSource}."));
            }
            else
            {
                imageEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Metadata, "No unambiguous vision projector selected; configure projectorPath to establish model evidence."));
            }

            if (configuration.Options.EnableVision is { } enabled)
            {
                imageEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Configuration, $"enableVision={enabled} from {configuration.VisionSource}."));
                if (!enabled)
                {
                    imageSupport = LLamaSupportState.Unsupported;
                }
            }

            bool imageAvailable = projector is not null && configuration.Options.EnableVision != false;
            imageEvidence.Add(
                new LLamaCapabilityEvidence(
                    LLamaEvidenceSource.Provider,
                    "Image decoding and MTMD evaluation are available; client creation must verify the configured model/projector pair."));

            LLamaSupportState audioSupport = LLamaSupportState.Unknown;
            List<LLamaCapabilityEvidence> audioEvidence = [];
            if (projector?.Metadata.TryGetValue("clip.has_audio_encoder", out string? audio) == true &&
                bool.TryParse(audio, out bool hasAudio))
            {
                audioSupport = hasAudio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported;
                audioEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Metadata, $"clip.has_audio_encoder={hasAudio}."));
            }

            audioEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Provider, "Audio input is not implemented."));

            bool hasTemplate = metadata.GetValueOrDefault("tokenizer.chat_template") is { Length: > 0 };
            LlamaToolProfile? toolProfile = LlamaToolProfile.Select(configuration.Options.ToolProfile!, metadata);
            LLamaCapabilityReport report = new LLamaCapabilityReport(
                Capability(
                    true,
                    hasTemplate ? LLamaSupportState.Supported : LLamaSupportState.Unknown,
                    [
                        new LLamaCapabilityEvidence(
                            LLamaEvidenceSource.Metadata,
                            $"Architecture '{arch}', context length {contextLength}; " +
                            (hasTemplate 
                                ? "chat template present. Decoder and template compatibility require native verification." 
                                : "chat template absent; native compatibility is unverified."))
                    ]),
                Capability(imageAvailable, imageSupport, imageEvidence),
                Capability(false, audioSupport, audioEvidence),
                PdfCapability(input, imageAvailable, LLamaVerificationStatus.Unverified),
                Capability(
                    toolProfile is not null,
                    configuration.Options.ToolProfile == "none" 
                        ? LLamaSupportState.Unsupported
                        : toolProfile is { IsNative: true } ? LLamaSupportState.Supported : LLamaSupportState.Unknown,
                    [
                        new LLamaCapabilityEvidence(
                            LLamaEvidenceSource.Configuration,
                            $"Tool profile '{configuration.Options.ToolProfile}' selected by {configuration.ToolSource}."),
                        new LLamaCapabilityEvidence(
                            LLamaEvidenceSource.Metadata,
                            toolProfile is { IsNative: true }
                                ? $"Reviewed {toolProfile.Id} chat-template SHA-256 '{toolProfile.TemplateHash}' with architecture '{arch}'; inferred protocol compatibility."
                                : "No reviewed native tool-template match."),
                        new LLamaCapabilityEvidence(
                            LLamaEvidenceSource.Provider,
                            toolProfile is { IsNative: true } 
                                ? $"Native {toolProfile.Id} rendering, required-mode grammar and complete schema validation are available; model tool-training quality is unverified."
                                : configuration.Options.ToolProfile == "generic-json"
                                    ? "Opt-in generic-json protocol with grammar constraints and complete schema validation is available; model tool-training quality is unverified."
                                    : "No implemented tool profile selected; template keywords do not verify tool-training quality.")
                    ]));

            Dictionary<string, object> properties = new()
            {
                ["arch"] = arch,
                ["path"] = model.Path,
                ["llama.capabilities"] = report,
                ["llama.options"] = configuration.Options,
                ["llama.input_options"] = input
            };

            properties[LlamaToolProfile.TemplateKey] = metadata.GetValueOrDefault("tokenizer.chat_template") ?? string.Empty;
            if (toolProfile is not null)
            {
                properties[LlamaToolProfile.ProfileKey] = toolProfile.Id;
            }

            string publisher = ModelPublishers.Unknown;
            if (metadata.TryGetValue("general.organization", out string? value1))
            {
                publisher = value1;
            }
            else if (metadata.TryGetValue("general.base_model.0.organization", out string? value2))

            {
                publisher = value2;
            }

            return new ModelInfo(
                publisher,
                id,
                $"{name} : {label}",
                contextLength,
                contextLength,
                report.Functions.IsSupported ? Features.Functions : Features.None,
                Modalities.Text | (imageAvailable ? Modalities.Image : (Modalities)0) | (report.Pdf.IsSupported ? Modalities.Pdf : (Modalities)0), Modalities.Text,
                new ReadOnlyDictionary<string, object>(properties));
        }

        /// <summary>
        /// Creates an unverified capability report from provider availability, inferred support, and evidence.
        /// </summary>
        private static LLamaCapability Capability(bool available, LLamaSupportState support, IEnumerable<LLamaCapabilityEvidence> evidence) =>
            new LLamaCapability(available, support, LLamaVerificationStatus.Unverified, evidence);

        /// <summary>
        /// Describes PDF preprocessing support for the configured input mode and available vision pipeline.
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
                        " PDFs have no native model capability.")]);
        }
    }
}
