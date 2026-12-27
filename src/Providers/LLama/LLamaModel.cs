using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using LLama.Native;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Providers.LLama;

/// <summary>
/// Builds local model information and capability evidence from GGUF metadata and resolved configuration.
/// </summary>
internal static class LLamaModel
{
    /// <summary>
    /// Selects one operation using managed metadata and explicit configuration, without native loading.
    /// </summary>
    internal static LLamaModelOptions Classify(GgufModelFile model, LLamaModelOptions options)
    {
        if (options.Operations is { } operation && operation is not
            (ModelOperations.None or ModelOperations.Chat or ModelOperations.Embeddings or ModelOperations.Reranking))
        {
            throw LLamaConfiguration.Error(model.Path, "operations must be None, Chat, Embeddings, or Reranking; combined flags are unsupported.");
        }

        if (options.EmbeddingDimensions is <= 0)
        {
            throw LLamaConfiguration.Error(model.Path, "embeddingDimensions must be positive.");
        }

        if (model.IsProjector)
        {
            if (options.Operations is not null || options.EmbeddingDimensions is not null)
            {
                throw LLamaConfiguration.Error(model.Path, "Operation and dimension overrides require a non-projector GGUF.");
            }

            return options with { Operations = ModelOperations.None };
        }

        if (options.Operations == ModelOperations.None)
        {
            return options;
        }

        string arch = model.Metadata.GetValueOrDefault("general.architecture") ?? string.Empty;
        int contextLength = LLamaModelCapabilities.ReadContextLength(model.Metadata, arch);
        (bool declared, int? pooling) = ReadPooling(model.Metadata, arch);
        // GGUF sequence pooling: 1 = mean, 2 = CLS, 3 = last; 4 = rank.
        if (pooling == 4)
        {
            if (options.Operations is ModelOperations.Chat or ModelOperations.Embeddings)
            {
                throw LLamaConfiguration.Error(model.Path, "Rank pooling cannot be configured for chat or one-vector-per-input embeddings.");
            }
        }

        int dimensions = options.EmbeddingDimensions ?? ReadInteger(
            model.Metadata.TryGetValue($"{arch}.embedding_length_out", out string? outputWidth)
                ? outputWidth
                : model.Metadata.GetValueOrDefault($"{arch}.embedding_length"));

        if (options.Operations is ModelOperations.Chat or ModelOperations.Embeddings or ModelOperations.Reranking)
        {
            if (string.IsNullOrWhiteSpace(arch) || contextLength <= 0)
            {
                throw LLamaConfiguration.Error(model.Path, "An explicit operation requires an architecture and positive context length.");
            }

            if (options.Operations == ModelOperations.Embeddings)
            {
                if (dimensions <= 0)
                {
                    throw LLamaConfiguration.Error(model.Path, "Embeddings require known positive dimensions; configure embeddingDimensions or valid GGUF embedding width metadata.");
                }

                return options with { EmbeddingDimensions = dimensions };
            }

            if (options.Operations == ModelOperations.Reranking && declared && pooling is null)
            {
                throw LLamaConfiguration.Error(model.Path, "Reranking requires an absent or recognized pooling_type declaration (0 through 4).");
            }

            return options;
        }

        bool encoder = arch is "bert" or "nomic-bert" or "jina-bert-v2";
        bool embeddingName = HasEmbeddingNameHint(model.Metadata.GetValueOrDefault("general.name")) ||
                             HasEmbeddingNameHint(model.Metadata.GetValueOrDefault("general.basename")) ||
                             HasEmbeddingNameHint(Path.GetFileNameWithoutExtension(model.Path));
        bool rerankingName = HasRerankingNameHint(model);
        bool rerankingTemplate = !string.IsNullOrWhiteSpace(model.Metadata.GetValueOrDefault("tokenizer.chat_template.rerank"));
        ModelOperations resolved;
        if (string.IsNullOrWhiteSpace(arch) || contextLength <= 0 || (declared && pooling is null))
        {
            resolved = ModelOperations.None;
        }
        else if (pooling == 4 || (rerankingTemplate && rerankingName))
        {
            resolved = ModelOperations.Reranking;
        }
        else if (pooling is 1 or 2 or 3)
        {
            resolved = dimensions > 0 ? ModelOperations.Embeddings : ModelOperations.None;
        }
        else
        {
            resolved = encoder || embeddingName || rerankingName || rerankingTemplate ? ModelOperations.None : ModelOperations.Chat;
        }
        return options with
        {
            Operations = resolved,
            EmbeddingDimensions = resolved == ModelOperations.Embeddings ? dimensions : options.EmbeddingDimensions
        };
    }

    private static int ReadInteger(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : 0;

    private static (bool Declared, int? Value) ReadPooling(IReadOnlyDictionary<string, string> metadata, string arch)
    {
        if (!metadata.TryGetValue($"{arch}.pooling_type", out string? value))
        {
            return (false, null);
        }

        return (true, int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pooling) &&
                      pooling is >= 0 and <= 4 ? pooling : null);
    }

    /// <summary>
    /// Records the evidence used before classification replaces an automatic operation with its result.
    /// </summary>
    internal static string RerankingDetection(GgufModelFile model, bool explicitOverride) =>
        explicitOverride ? "explicit-override" :
        ReadPooling(model.Metadata, model.Metadata["general.architecture"]).Value == 4 ? "rank-pooling" : "template-and-name";

    private static bool HasRerankingNameHint(GgufModelFile model) =>
        HasNameToken(model.Metadata.GetValueOrDefault("general.name"), reranking: true) ||
        HasNameToken(model.Metadata.GetValueOrDefault("general.basename"), reranking: true) ||
        HasNameToken(Path.GetFileNameWithoutExtension(model.Path), reranking: true);

    private static bool HasEmbeddingNameHint(string? name) => HasNameToken(name, reranking: false);

    private static bool HasNameToken(string? name, bool reranking)
    {
        ReadOnlySpan<char> value = name.AsSpan();
        int start = 0;
        for (int i = 0; i <= value.Length; i++)
        {
            if (i < value.Length && char.IsLetterOrDigit(value[i]))
            {
                continue;
            }

            ReadOnlySpan<char> token = value[start..i];
            if (reranking
                ? token.Equals("rerank", StringComparison.OrdinalIgnoreCase) ||
                  token.Equals("reranker", StringComparison.OrdinalIgnoreCase) ||
                  token.Equals("reranking", StringComparison.OrdinalIgnoreCase)
                : token.Equals("embed", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("embedding", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("embeddings", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            start = i + 1;
        }

        return false;
    }

    /// <summary>
    /// Creates model information with metadata-based capability reports without loading native model weights.
    /// </summary>
    internal static ModelInfo Discover(
        GgufModelFile model,
        LLamaModelConfiguration configuration,
        LLamaInputOptions input)
    {
        IReadOnlyDictionary<string, string> metadata = model.Metadata;
        string arch = metadata["general.architecture"];
        int contextLength = LLamaModelCapabilities.ReadContextLength(metadata, arch);
        string id = Path.GetFileNameWithoutExtension(model.Path);
        string name = metadata.GetValueOrDefault("general.name") is { Length: > 0 } modelName ? modelName : id;
        LLamaFtype fileType = metadata.TryGetValue("general.file_type", out string? value) &&
                              Enum.TryParse(value, true, out LLamaFtype parsed)
            ? parsed
            : LLamaFtype.GUESSED;
        string label = fileType.ToString();
        int prefix = label.IndexOf("MOSTLY_", StringComparison.OrdinalIgnoreCase);
        if (prefix >= 0)
        {
            label = label[(prefix + "MOSTLY_".Length)..];
        }

        string publisher = metadata.GetValueOrDefault("general.organization") ??
                           metadata.GetValueOrDefault("general.base_model.0.organization") ?? ModelPublishers.Unknown;
        Dictionary<string, object> properties = new()
        {
            ["arch"] = arch,
            ["path"] = model.Path,
            ["llama.options"] = configuration.Options
        };
        foreach (string suffix in new[] { "embedding_length", "embedding_length_out", "pooling_type", "attention.causal" })
        {
            string key = $"{arch}.{suffix}";
            if (metadata.TryGetValue(key, out string? retained))
            {
                properties[key] = retained;
            }
        }

        if (configuration.Options.Operations == ModelOperations.Reranking)
        {
            properties["llama.reranking_detection"] = configuration.RerankingDetection!;
            if (metadata.TryGetValue("tokenizer.chat_template.rerank", out string? rerankTemplate))
            {
                properties["tokenizer.chat_template.rerank"] = rerankTemplate;
            }

            string labelsKey = $"{arch}.classifier.output_labels";
            if (metadata.TryGetValue(labelsKey, out string? labels))
            {
                // Empty strings mark invalid declarations; valid arrays are canonical JSON from the reader.
                properties[labelsKey] = labels.Length == 0
                    ? (object)string.Empty
                    : Array.AsReadOnly(JsonSerializer.Deserialize<string[]>(labels)!);
            }

            return new ModelInfo(id)
            {
                Publisher = publisher,
                Name = $"{name} : {label}",
                ContextLength = contextLength,
                Properties = properties,
                Capabilities = new ModelCapabilities { Reranking = true, Functions = false },
                InputModality = Modalities.Text,
                OutputModality = Modalities.Scalar,
                Reasoning = ReasoningCapabilities.None
            };
        }

        bool embedding = configuration.Options.Operations == ModelOperations.Embeddings;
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
            if (!enabled && !embedding)
            {
                imageSupport = LLamaSupportState.Unsupported;
            }
        }

        bool imageAvailable = !embedding && projector is not null && configuration.Options.EnableVision != false;
        imageEvidence.Add(
            new LLamaCapabilityEvidence(
                LLamaEvidenceSource.Provider,
                embedding
                    ? "The embedding generator accepts string input."
                    : "Image decoding and MTMD evaluation are available; client creation must verify the configured model/projector pair."));

        LLamaSupportState audioSupport = LLamaSupportState.Unknown;
        List<LLamaCapabilityEvidence> audioEvidence = [];
        if (projector?.Metadata.TryGetValue("clip.has_audio_encoder", out string? audio) == true &&
            bool.TryParse(audio, out bool hasAudio))
        {
            audioSupport = hasAudio ? LLamaSupportState.Supported : LLamaSupportState.Unsupported;
            audioEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Metadata, $"clip.has_audio_encoder={hasAudio}."));
        }

        audioEvidence.Add(new LLamaCapabilityEvidence(LLamaEvidenceSource.Provider, "Audio input is not implemented."));
        LLamaCapability imageCapability = Capability(imageAvailable, imageSupport, imageEvidence);
        LLamaCapability audioCapability = Capability(false, audioSupport, audioEvidence);

        if (embedding)
        {
            properties["llama.capabilities"] = new LLamaCapabilityReport(
                Capability(true, ReadPooling(metadata, arch).Value is 1 or 2 or 3
                    ? LLamaSupportState.Supported
                    : LLamaSupportState.Unknown, []),
                imageCapability,
                audioCapability,
                Capability(false, LLamaSupportState.Unsupported, []),
                Capability(false, LLamaSupportState.Unknown, []));

            int dimensions = configuration.Options.EmbeddingDimensions!.Value;
            return new ModelInfo(id)
            {
                Publisher = publisher,
                Name = $"{name} : {label}",
                ContextLength = contextLength,
                Properties = properties,
                Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
                Embedding = new EmbeddingModelDetails { DefaultDimensions = dimensions, SupportsDimensionReduction = dimensions > LLamaEmbeddingGenerator.MinimumDimensions },
                InputModality = Modalities.Text,
                OutputModality = Modalities.Vector,
                Reasoning = ReasoningCapabilities.None
            };
        }

        bool hasTemplate = metadata.GetValueOrDefault("tokenizer.chat_template") is { Length: > 0 };
        LLamaToolProfile? toolProfile = LLamaToolProfile.Select(configuration.Options.ToolProfile!, metadata);
        LLamaCapabilityReport report = new(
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
            imageCapability,
            audioCapability,
            PdfCapability(input, imageAvailable, LLamaVerificationStatus.Unverified),
            Capability(
                toolProfile is not null,
                configuration.Options.ToolProfile == "none"
                    ? LLamaSupportState.Unsupported
                    : toolProfile is { IsNative: true }
                        ? LLamaSupportState.Supported
                        : LLamaSupportState.Unknown,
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

        properties["llama.capabilities"] = report;
        properties["llama.input_options"] = input;

        properties[LLamaToolProfile.TemplateKey] = metadata.GetValueOrDefault("tokenizer.chat_template") ?? string.Empty;
        if (toolProfile is not null)
        {
            properties[LLamaToolProfile.ProfileKey] = toolProfile.Id;
        }

        return new ModelInfo(id)
        {
            Publisher = publisher,
            Name = $"{name} : {label}",
            MaxOutputTokens = contextLength,
            ContextLength = contextLength,
            InputModality = Modalities.Text | (imageAvailable ? Modalities.Image : (Modalities)0) | (report.Pdf.IsSupported ? Modalities.Pdf : (Modalities)0),
            OutputModality = Modalities.Text,
            Properties = new ReadOnlyDictionary<string, object>(properties),
            Reasoning = ReasoningCapabilities.None,
            Capabilities = new ModelCapabilities { Chat = true, Functions = report.Functions.IsSupported }
        };
    }

    /// <summary>
    /// Creates an unverified capability report from provider availability, inferred support, and evidence.
    /// </summary>
    private static LLamaCapability Capability(bool available, LLamaSupportState support, IEnumerable<LLamaCapabilityEvidence> evidence) =>
        new(available, support, LLamaVerificationStatus.Unverified, evidence);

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
                    " PDFs have no native model capability.")
            ]);
    }
}
