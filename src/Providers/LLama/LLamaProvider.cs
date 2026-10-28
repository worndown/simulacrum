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
        private static readonly Regex FileTypeRegex = new Regex(@"MOSTLY_(?<type>.+)", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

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

        /// <inheritdoc />
        public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize, int gpuLayerCount)
        {
            return new LLamaChatClient(modelInfo, contextSize, gpuLayerCount);
        }

        /// <summary>
        /// Enumerates local LLaMA models in the specified directory path.
        /// </summary>
        /// <param name="modelsDirectoryPath">The path to the LLaMA models directory.</param>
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
        /// Retrieves model metadata and constructs a LlamaModelInfo instance from the specified model file.
        /// </summary>
        /// <param name="modelPath">The file path to the model.</param>
        /// <returns>A LlamaModelInfo instance containing model metadata, or null if loading fails.</returns>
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

        private static LLamaFtype GetModelFileType(IReadOnlyDictionary<string, string> meta)
        {
            if (meta.TryGetValue("general.file_type", out string? fileType) &&
                Enum.TryParse(fileType, true, out LLamaFtype result))
            {
                return result;
            }

            return LLamaFtype.GUESSED;
        }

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

        private static int ReadInt(IReadOnlyDictionary<string, string> meta, string key) =>
            int.Parse(meta[key], CultureInfo.InvariantCulture);
    }
}
