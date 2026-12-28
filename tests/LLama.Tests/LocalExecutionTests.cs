using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.GgufTestFiles;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class LocalExecutionTests
{
    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(false, 1)]
    [DataRow(false, 2)]
    [DataRow(true, 0)]
    [DataRow(true, 1)]
    [DataRow(true, 2)]
    public async Task ChatFactories_AcceptDiscoveredAndExplicitDescriptorsWithAllOverloads(bool explicitDescriptor, int overload)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        int creations = 0;
        using LLamaModelProvider provider = new(new() { ModelsDirectoryPath = files.DirectoryPath }, (model, context, layers) =>
        {
            creations++;
            Assert.AreEqual(path, model.Properties!["path"]);
            Assert.AreEqual(overload == 0 ? 4096 : 512, context);
            Assert.AreEqual(overload == 2 ? 7 : -1, layers);
            return new LLamaChatClient(Verify(model), context, _ => new ScriptedBackend());
        });
        ModelInfo model = explicitDescriptor ? Descriptor(path, ModelOperations.Chat) : (await provider.GetModelsAsync()).Single();
        using IChatClient client = overload switch
        {
            0 => provider.GetChatClient(model),
            1 => provider.GetChatClient(model, 512),
            _ => provider.GetChatClient(model, 512, 7)
        };
        Assert.IsNotNull(await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]));
        ModelInfo verified = (ModelInfo)client.GetService(typeof(ModelInfo))!;
        Assert.IsFalse(verified.Capabilities.Functions);
        Assert.AreEqual(LLamaVerificationStatus.Verified, LLamaModelCapabilities.GetReport(verified).Text.Verification);
        Assert.AreEqual(1, creations);
        if (explicitDescriptor)
        {
            files.Model("added.gguf");
            Assert.HasCount(2, await provider.GetModelsAsync());
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task EmbeddingFactories_ForwardValidatedLocalSettingsAndPreserveDimensionChecks(bool explicitDescriptor, bool explicitOptions)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding(dimensions: 128, pooling: 2);
        int creations = 0;
        using LLamaModelProvider provider = new(new() { ModelsDirectoryPath = files.DirectoryPath },
            (_, _, _) => throw new AssertFailedException("Embeddings must not create a chat client."),
            (model, options) =>
            {
                creations++;
                LLamaEmbeddingGenerator.ExecutionParameters execution = LLamaEmbeddingGenerator.ValidateExecution(model, options);
                Assert.AreEqual(path, execution.ModelPath);
                Assert.AreEqual(explicitOptions ? 128u : explicitDescriptor ? 4096u : 512u, execution.ContextSize);
                Assert.AreEqual(explicitOptions ? 3 : -1, execution.GpuLayerCount);
                Assert.AreEqual(explicitOptions ? 64u : 512u, execution.ResolvedBatchSize);
                Assert.AreEqual(execution.ResolvedBatchSize, execution.ResolvedUBatchSize);
                Assert.AreEqual("2", model.Properties!["bert.pooling_type"]);
                return new LLamaEmbeddingGenerator((_, _) => Task.FromResult<IReadOnlyList<float[]>>([new float[128]]),
                    model, _ => 2, execution.ContextSize, execution.ResolvedBatchSize);
            });
        ModelInfo model = explicitDescriptor ? Descriptor(path, ModelOperations.Embeddings) : (await provider.GetModelsAsync()).Single();
        using IEmbeddingGenerator<string, Embedding<float>> client = explicitOptions
            ? provider.GetEmbeddingGenerator(model, new() { ContextSize = 128, GpuLayerCount = 3, BatchSize = 64, MicroBatchSize = 64 })
            : provider.GetEmbeddingGenerator(model);
        Assert.AreEqual(128, (await client.GenerateAsync(["hello"]))[0].Vector.Length);
        Assert.AreEqual(64, (await client.GenerateAsync(["hello"], new() { Dimensions = 64 }))[0].Vector.Length);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.GenerateAsync(["hello"], new() { Dimensions = 129 }));
        Assert.AreEqual(1, creations);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task RerankingFactories_SelectTheProfileAndReportRuntimeScoreKind(bool explicitDescriptor, bool explicitOptions)
    {
        using GgufTestFiles files = new();
        string path = RankFile(files);
        ScriptedRerankingBackend? backend = null;
        using LLamaModelProvider provider = new(new() { ModelsDirectoryPath = files.DirectoryPath },
            (_, _, _) => throw new AssertFailedException("Reranking must not create a chat client."),
            createRerankingBackend: (model, execution, profile) =>
            {
                Assert.AreEqual(path, execution.ModelPath);
                Assert.AreEqual(explicitOptions ? 128 : 4096, execution.ContextSize);
                Assert.AreEqual(explicitOptions ? 4 : -1, execution.GpuLayerCount);
                Assert.AreEqual(explicitOptions ? 64 : 512, execution.BatchSize);
                Assert.AreEqual(explicitOptions ? 16 : 512, execution.MicroBatchSize);
                Assert.AreEqual(RerankScoreKind.Probability, profile.ScoreKind);
                backend = new() { ContextSize = execution.ContextSize, BatchSize = execution.BatchSize };
                backend.Outputs.Enqueue([0.2f, 0.8f]);
                backend.Outputs.Enqueue([0.7f, 0.3f]);
                return backend;
            });
        ModelInfo model = explicitDescriptor ? Descriptor(path, ModelOperations.Reranking) : (await provider.GetModelsAsync()).Single();
        model = model with { Reranking = new() { ScoreKind = RerankScoreKind.Logit } };
        using IReranker client = explicitOptions
            ? provider.GetReranker(model, new() { ContextSize = 128, GpuLayerCount = 4, BatchSize = 64, MicroBatchSize = 16 })
            : provider.GetReranker(model);
        RerankResponse response = await client.RerankAsync("query", ["first", "second"], new() { TopN = 1, Instruction = "custom" });
        Assert.AreEqual(RerankScoreKind.Probability, response.ScoreKind);
        Assert.HasCount(1, response.Results);
        Assert.AreEqual(1, response.Results[0].Index);
        Assert.AreEqual(0.7f, response.Results[0].Score);
        Assert.IsTrue(backend!.Prompts.Any(prompt => prompt.Contains("custom", StringComparison.Ordinal)));
    }

    public static IEnumerable<object[]> InvalidMetadata =>
        from operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings, ModelOperations.Reranking }
        from scenario in new[] { "operation-unknown", "operation-false", "context", "architecture", "options-type", "options-operation", "dimensions", "input-type", "input-limits" }
        select new object[] { operation, scenario };

    [TestMethod]
    [DynamicData(nameof(InvalidMetadata))]
    public void IncompleteMetadata_FailsBeforeAnyBackendOrNativeInitialization(ModelOperations operation, string scenario)
    {
        using GgufTestFiles files = new();
        ModelInfo model = Descriptor(files.Model(), operation);
        Dictionary<string, object> properties = model.Properties!.ToDictionary();
        model = scenario switch
        {
            "operation-unknown" => model with { Capabilities = new() },
            "operation-false" => model with { Capabilities = new() { Chat = false, Embeddings = false, Reranking = false } },
            "context" => model with { ContextLength = null },
            _ => model
        };
        switch (scenario)
        {
            case "architecture": properties.Remove("arch"); break;
            case "options-type": properties["llama.options"] = "invalid"; break;
            case "options-operation": properties["llama.options"] = new LLamaModelOptions { Operations = ModelOperations.Chat | ModelOperations.Embeddings }; break;
            case "dimensions": properties["llama.options"] = new LLamaModelOptions { EmbeddingDimensions = -1 }; break;
            case "input-type": properties["llama.input_options"] = "invalid"; break;
            case "input-limits": properties["llama.input_options"] = new LLamaInputOptions { MaxImages = 0 }; break;
        }
        model = model with { Properties = properties };
        int creations = 0;
        using LLamaModelProvider provider = RejectBackends(files, () => creations++);
        Assert.ThrowsExactly<ArgumentException>(() => Create(provider, model, operation));
        Assert.AreEqual(0, creations);
        Assert.AreEqual(0, RegressionHarnessTests.NativeInitializationAttempts);
    }

    [TestMethod]
    [DataRow(ModelOperations.Chat)]
    [DataRow(ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Reranking)]
    public void MissingFilesAndProjectors_FailBeforeBackendCreation(ModelOperations operation)
    {
        using GgufTestFiles files = new();
        int creations = 0;
        using LLamaModelProvider provider = RejectBackends(files, () => creations++);
        ModelInfo model = Descriptor(Path.Combine(files.DirectoryPath, "missing.gguf"), operation);
        Assert.ThrowsExactly<FileNotFoundException>(() => Create(provider, model, operation));
        Dictionary<string, object> properties = model.Properties!.ToDictionary();
        properties["path"] = files.Model();
        properties["llama.options"] = new LLamaModelOptions { ProjectorPath = Path.Combine(files.DirectoryPath, "missing-projector.gguf") };
        model = model with { Properties = properties };
        FileNotFoundException error = Assert.ThrowsExactly<FileNotFoundException>(() => Create(provider, model, operation));
        Assert.AreEqual(((LLamaModelOptions)properties["llama.options"]).ProjectorPath, error.FileName);
        Assert.AreEqual(0, creations);
        Assert.AreEqual(0, RegressionHarnessTests.NativeInitializationAttempts);
    }

    [TestMethod]
    [DataRow("unknown-width")]
    [DataRow("0")]
    [DataRow("4")]
    [DataRow("99")]
    [DataRow("invalid")]
    public void UnknownWidthAndInvalidPooling_FailBeforeNativeLoading(string scenario)
    {
        using GgufTestFiles files = new();
        ModelInfo model = Descriptor(files.Embedding(), ModelOperations.Embeddings);
        if (scenario == "unknown-width")
        {
            model = model with { Embedding = new() };
            Assert.ThrowsExactly<ArgumentException>(() => new LLamaEmbeddingGenerator(model));
        }
        else
        {
            Dictionary<string, object> properties = model.Properties!.ToDictionary();
            properties["bert.pooling_type"] = scenario;
            model = model with { Properties = properties };
            Assert.ThrowsExactly<NotSupportedException>(() => new LLamaEmbeddingGenerator(model));
        }
        Assert.AreEqual(0, RegressionHarnessTests.NativeInitializationAttempts);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LocalRequests_RejectIncompatibleOptionsWithoutCreatingGenerationBackends(bool streaming)
    {
        int creations = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            creations++;
            return new ScriptedBackend();
        });
        foreach ((ChatOptions options, Type expected) in new (ChatOptions, Type)[]
        {
            (new() { ModelId = "different" }, typeof(NotSupportedException)),
            (new() { Temperature = -1 }, typeof(ArgumentOutOfRangeException)),
            (new() { Reasoning = new() { Effort = ReasoningEffort.Low } }, typeof(NotSupportedException)),
            (new() { ReasoningEffortOverride = "max" }, typeof(NotSupportedException)),
            (new() { ResponseFormat = ChatResponseFormat.Json }, typeof(NotSupportedException)),
            (new() { Tools = [AIFunctionFactory.Create(() => "value", "lookup")] }, typeof(NotSupportedException))
        })
        {
            Exception error = await Assert.ThrowsAsync<Exception>(async () =>
            {
                if (streaming)
                {
                    await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hello")], options)) { }
                }
                else
                {
                    await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")], options);
                }
            });
            Assert.AreEqual(expected, error.GetType());
        }
        Assert.AreEqual(0, creations);
    }

    [TestMethod]
    public async Task ChatVerification_PreservesOtherOperationDetailsAndMatchesCanonicalFilePaths()
    {
        using GgufTestFiles files = new();
        string path = files.Model("one/same.gguf");
        files.Model("two/same.gguf");
        files.Embedding();
        files.Embedding("rank.gguf", pooling: 4);
        using LLamaModelProvider provider = new(new() { ModelsDirectoryPath = files.DirectoryPath },
            (model, context, _) => new LLamaChatClient(Verify(model), context, _ => new ScriptedBackend()));
        await provider.GetModelsAsync();
        provider.UpdateChatModels(model => (string)model.Properties!["path"] == path ? model with
        {
            Capabilities = model.Capabilities with { Embeddings = true, Reranking = true },
            Embedding = new() { DefaultDimensions = 128, SupportsDimensionReduction = true },
            Reranking = new() { ScoreKind = RerankScoreKind.Logit },
            Properties = new Dictionary<string, object>(model.Properties)
            {
                ["operation-details"] = new[] { "retain" }, ["bert.pooling_type"] = "1"
            }
        } : model);
        IReadOnlyList<ModelInfo> previous = await provider.GetModelsAsync();
        ModelInfo original = previous.Single(model => (string)model.Properties!["path"] == path);
        string equivalentPath = Path.Combine(Path.GetDirectoryName(path)!, ".", Path.GetFileName(path));
        using IChatClient client = provider.GetChatClient(Descriptor(equivalentPath, ModelOperations.Chat), 512, 0);
        IReadOnlyList<ModelInfo> current = await provider.GetModelsAsync();
        ModelInfo updated = current.Single(model => Path.GetFullPath((string)model.Properties!["path"]) == path);
        Assert.AreSame(original.Embedding, updated.Embedding);
        Assert.AreSame(original.Reranking, updated.Reranking);
        Assert.IsTrue(updated.Capabilities.Embeddings);
        Assert.IsTrue(updated.Capabilities.Reranking);
        CollectionAssert.AreEqual(new[] { "retain" }, ((IEnumerable<string>)updated.Properties!["operation-details"]).ToArray());
        Assert.AreEqual("1", updated.Properties["bert.pooling_type"]);
        Assert.AreEqual(LLamaVerificationStatus.Verified, LLamaModelCapabilities.GetReport(updated).Text.Verification);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, LLamaModelCapabilities.GetReport(original).Text.Verification);
        for (int index = 0; index < previous.Count; index++)
        {
            if (!ReferenceEquals(previous[index], original)) Assert.AreSame(previous[index], current[index]);
        }
    }

    [TestMethod]
    public void ChatConstruction_ValidatesFilesTypedOptionsAndReasoningBeforeNativeInitialization()
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        ModelInfo model = Descriptor(path, ModelOperations.Chat);
        Assert.ThrowsExactly<ArgumentNullException>(() => new LLamaChatClient(null!, 128));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new LLamaChatClient(model, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new LLamaChatClient(model, 4097));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new LLamaChatClient(model, 128, -2));
        foreach (object? invalidPath in new object?[] { null, "", "  ", 123 })
        {
            ModelInfo invalid = model with { Properties = new Dictionary<string, object> { ["arch"] = "llama", ["path"] = invalidPath! } };
            Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaChatClient(invalid, 128));
        }
        ModelInfo invalidProfile = model with
        {
            Properties = new Dictionary<string, object>(model.Properties!) { ["llama.options"] = new LLamaModelOptions { ToolProfile = "qwen-json" } }
        };
        Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaChatClient(invalidProfile, 128));
        ModelInfo invalidReasoning = model with { Reasoning = new() { IsSupported = false, CanDisable = true } };
        Assert.ThrowsExactly<ArgumentException>(() => new LLamaChatClient(invalidReasoning, 128));
        Assert.AreEqual(0, RegressionHarnessTests.NativeInitializationAttempts);
    }

    private static IDisposable Create(LLamaModelProvider provider, ModelInfo model, ModelOperations operation) => operation switch
    {
        ModelOperations.Chat => provider.GetChatClient(model, model.ContextLength ?? 128, 0),
        ModelOperations.Embeddings => provider.GetEmbeddingGenerator(model),
        _ => provider.GetReranker(model)
    };

    private static LLamaModelProvider RejectBackends(GgufTestFiles files, Action onCreate) => new(new() { ModelsDirectoryPath = files.DirectoryPath },
        (_, _, _) => { onCreate(); throw new AssertFailedException("Unexpected chat backend."); },
        (_, _) => { onCreate(); throw new AssertFailedException("Unexpected embedding backend."); },
        (_, _, _) => { onCreate(); throw new AssertFailedException("Unexpected reranking backend."); });

    private static ModelInfo Descriptor(string path, ModelOperations operation) => new(operation == ModelOperations.Reranking ? "Qwen3-Reranker-explicit" : "explicit")
    {
        ContextLength = 4096,
        Capabilities = new() { Chat = operation == ModelOperations.Chat, Embeddings = operation == ModelOperations.Embeddings, Reranking = operation == ModelOperations.Reranking, Functions = true },
        Embedding = operation == ModelOperations.Embeddings ? new() { DefaultDimensions = 128 } : null,
        Properties = new Dictionary<string, object>
        {
            ["path"] = path,
            ["arch"] = operation == ModelOperations.Embeddings ? "bert" : operation == ModelOperations.Reranking ? "qwen3" : "llama",
            ["bert.pooling_type"] = "2",
            ["qwen3.classifier.output_labels"] = new[] { "yes", "no" },
            ["tokenizer.chat_template.rerank"] = LLamaRerankTemplate.Reference
        }
    };

    internal static ModelInfo Verify(ModelInfo model) => LLamaModelCapabilities.VerifyImages(
        LLamaModelCapabilities.VerifyText(model, new(new Dictionary<string, string> { ["general.architecture"] = "llama" }, 4096, false, true, false, true)), null);

    private static string RankFile(GgufTestFiles files)
    {
        string path = files.Write("Qwen3-Reranker.gguf", String("general.architecture", "qwen3"), Int("qwen3.context_length", 4096),
            Int("qwen3.pooling_type", 4), StringArray("qwen3.classifier.output_labels", "yes", "no"), String("tokenizer.chat_template.rerank", LLamaRerankTemplate.Reference));
        using FileStream stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        using BinaryWriter writer = new(stream);
        stream.Position = 8;
        writer.Write(1UL);
        stream.Position = stream.Length;
        WriteString(writer, "cls.output.weight");
        writer.Write(2u);
        writer.Write(1024UL);
        writer.Write(2UL);
        writer.Write(30u);
        writer.Write(0UL);
        return path;
    }
}
