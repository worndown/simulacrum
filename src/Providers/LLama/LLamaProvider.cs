using System.Globalization;
using System.Text.RegularExpressions;
using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Local LLaMA provider.
    /// </summary>
    internal class LLamaProvider : AIProvider, IAIProvider
    {
        /// <summary>
        /// Extracts the weight format or quantization label from a MOSTLY_ file type name.
        /// </summary>
        private static readonly Regex FileTypeRegex = new Regex(@"MOSTLY_(?<type>.+)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// Environment variable containing the directory searched for local GGUF models.
        /// </summary>
        public const string ModelsPathEnvVar = "LLAMA_MODELS_PATH";

        /// <summary>
        /// Initializes a new instance of the LLamaProvider class.
        /// </summary>
        public LLamaProvider()
            : base(Provider.LLama)
        {
            string? modelsPath = SystemUtil.GetEnvironmentVariableValue(ModelsPathEnvVar);
            this.EnumerateLocalModels(modelsPath);
        }

        /// <summary>
        /// Initializes a new instance of the LLamaProvider class with the specified model path.
        /// </summary>
        /// <param name="modelsDirectoryPath">The path to the LLaMA models directory.</param>
        public LLamaProvider(string modelsDirectoryPath)
            : base(Provider.LLama)
        {
            this.EnumerateLocalModels(modelsDirectoryPath);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            // We have nothing to dispose here at the moment
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            // Use max context length from model metadata for the chat client
            return this.GetChatClient(modelInfo, modelInfo.ContextLength);
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <param name="deploymentName">Model deployment name.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo, string deploymentName)
        {
            throw new NotSupportedException("Deployment names are not supported for LLaMA models.");
        }

        /// <summary>
        /// Creates a chat client for the specified model with the specified context size.
        /// </summary>
        /// <param name="modelInfo">Model information used to configure the chat client.</param>
        /// <param name="contextSize">Maximum number of tokens for the chat context.</param>
        /// <returns>Ready to use instance of IChatClient.</returns>
        /// <remarks>
        /// This method is intended for local LLaMA models only, and will throw an exception if used with other providers.
        /// </remarks>
        public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize)
        {
            return new LLamaChatClient(modelInfo, contextSize);
        }

        /// <summary>
        /// Creates a local LLaMA chat client with the specified context size and GPU offload layer count.
        /// </summary>
        /// <param name="modelInfo">Model information used to configure the chat client.</param>
        /// <param name="contextSize">Maximum number of tokens for the chat context.</param>
        /// <param name="gpuLayerCount">Layers to offload: -1 for all layers, 0 for CPU, or a positive layer count.</param>
        /// <returns>A ready to use chat client.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize, int gpuLayerCount)
        {
            return new LLamaChatClient(modelInfo, contextSize, gpuLayerCount);
        }

        /// <summary>
        /// Recursively discovers GGUF files and populates <see cref="AIProvider.SupportedModels"/> with their model metadata.
        /// </summary>
        /// <param name="modelsDirectoryPath">The path to the LLaMA models directory.</param>
        /// <remarks>Files whose model metadata cannot be loaded are skipped.</remarks>
        /// <exception cref="ArgumentException">The directory path is null, empty, or whitespace.</exception>
        /// <exception cref="DirectoryNotFoundException">The specified directory does not exist.</exception>
        /// <exception cref="InvalidOperationException">The directory and its subdirectories contain no GGUF files.</exception>
        private void EnumerateLocalModels(string? modelsDirectoryPath)
        {
            if (string.IsNullOrWhiteSpace(modelsDirectoryPath))
            {
                throw new ArgumentException($"The {ModelsPathEnvVar} environment variable or the modelsDirectoryPath parameter must be set to a valid directory path.", nameof(modelsDirectoryPath));
            }

            if (!Directory.Exists(modelsDirectoryPath))
            {
                throw new DirectoryNotFoundException($"The LLaMA models directory '{modelsDirectoryPath}' does not exist.");
            }

            List<string> localModels = Directory.EnumerateFiles(
                modelsDirectoryPath,
                "*.gguf",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MatchCasing = MatchCasing.CaseInsensitive,
                    MatchType = MatchType.Simple,
                    ReturnSpecialDirectories = false
                }).ToList();

            if (localModels.Count == 0)
            {
                throw new InvalidOperationException("No local LLaMA models found in the specified directory.");
            }

            List<IModelInfo> supportedModels = [];
            foreach (string modelPath in localModels)
            {
                IModelInfo? modelInfo = GetModelInfo(modelPath);
                if (modelInfo is not null)
                {
                    supportedModels.Add(modelInfo);
                }
            }

            this.SupportedModels = supportedModels;
        }

        /// <summary>
        /// Reads GGUF metadata using a vocabulary-only CPU load and constructs a <see cref="ModelInfo"/> instance.
        /// </summary>
        /// <param name="modelPath">The file path to the model.</param>
        /// <returns>Model information, or null if loading the file or reading its metadata fails.</returns>
        /// <remarks>Failures are written to the console before returning null.</remarks>
        private static IModelInfo? GetModelInfo(string modelPath)
        {
            try
            {
                ModelParams probeParams = new ModelParams(modelPath)
                {
                    VocabOnly = true,
                    GpuLayerCount = 0,
                };

                using (LLamaWeights probe = LLamaWeights.LoadFromFile(probeParams))
                {
                    string modelId = Path.GetFileNameWithoutExtension(modelPath);

                    IReadOnlyDictionary<string, string> meta = probe.Metadata;
                    string arch = meta["general.architecture"];
                    string modelName = meta["general.name"];
                    int contextLength = ReadInt(meta, $"{arch}.context_length");
                    string modelQuant = GetModelQuantizationLabel(meta);

                    return new ModelInfo(
                        Provider.LLama,
                        modelId,
                        $"{modelName} : {modelQuant}",
                        maxTokens: contextLength,
                        contextLength,
                        Features.None,
                        Modalities.Text,
                        Modalities.Text,
                        HostedTools.None,
                        new Dictionary<string, object>
                        {
                            ["arch"] = arch,
                            ["path"] = modelPath,
                        });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
            }

            return null;
        }

        /// <summary>
        /// Reads the model's weight file type from GGUF metadata.
        /// </summary>
        /// <param name="meta">The GGUF model metadata.</param>
        /// <returns>The parsed file type, or <see cref="LLamaFtype.GUESSED"/> if the value is missing or cannot be parsed.</returns>
        private static LLamaFtype GetModelFileType(IReadOnlyDictionary<string, string> meta)
        {
            if (meta.TryGetValue("general.file_type", out string? fileType) &&
                Enum.TryParse(fileType, true, out LLamaFtype result))
            {
                return result;
            }

            return LLamaFtype.GUESSED;
        }

        /// <summary>
        /// Gets a display label for the model's weight format or quantization.
        /// </summary>
        /// <param name="meta">The GGUF model metadata.</param>
        /// <returns>The file type name with its MOSTLY_ prefix removed when present; otherwise, the full file type name.</returns>
        private static string GetModelQuantizationLabel(IReadOnlyDictionary<string, string> meta)
        {
            LLamaFtype fileType = GetModelFileType(meta);
            string stringValue = fileType.ToString();
            Match match = FileTypeRegex.Match(stringValue);
            if (match.Success)
            {
                return match.Groups["type"].Value;
            }

            return stringValue;
        }

        /// <summary>
        /// Reads a required integer metadata value using invariant culture.
        /// </summary>
        /// <param name="meta">The GGUF model metadata.</param>
        /// <param name="key">The required metadata key.</param>
        /// <returns>The parsed 32-bit integer value.</returns>
        private static int ReadInt(IReadOnlyDictionary<string, string> meta, string key) =>
            int.Parse(meta[key], CultureInfo.InvariantCulture);
    }
}
