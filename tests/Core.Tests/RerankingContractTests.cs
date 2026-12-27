using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingContractTests
{
    [TestMethod]
    public async Task LegacySourceProvider_DefaultsToEmptyCatalogAndUnsupportedFactories()
    {
        using IModelProvider provider = new LegacyModelProvider();
        ModelInfo model = RerankingModelInfoTests.Model;

        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        NotSupportedException defaultException = Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(model));
        Assert.AreEqual("Reranking is not supported by this provider.", defaultException.Message);
        NotSupportedException optionsException = Assert.ThrowsExactly<NotSupportedException>(
            () => provider.GetReranker(model, new LLamaRerankingOptions()));
        Assert.AreEqual("Local reranking execution options are not supported by this provider.", optionsException.Message);
        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    public void DefaultFactories_ThrowImmediatelyWithoutValidatingArgumentsOrRuntimeOptions()
    {
        using IModelProvider provider = new LegacyModelProvider();
        LLamaRerankingOptions options = new()
        {
            ContextSize = 0, GpuLayerCount = -2, BatchSize = -1, MicroBatchSize = 0
        };

        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker((ModelInfo)null!));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(null!, options));
        Assert.ThrowsExactly<NotSupportedException>(() => provider.GetReranker(null!, null!));
    }

    [TestMethod]
    public void LocalOptions_DefaultToModelContextIndependentBatchDefaultsAndAllGpuLayers()
    {
        LLamaRerankingOptions options = new();

        Assert.IsNull(options.ContextSize);
        Assert.AreEqual(-1, options.GpuLayerCount);
        Assert.IsNull(options.BatchSize);
        Assert.IsNull(options.MicroBatchSize);
    }

    [TestMethod]
    public void LocalOptions_CanBeConfiguredAndCopiedWithoutChangingOriginal()
    {
        LLamaRerankingOptions original = new();
        LLamaRerankingOptions configured = original with
        {
            ContextSize = 2048, GpuLayerCount = 0, BatchSize = 512, MicroBatchSize = 128
        };

        Assert.AreEqual(2048, configured.ContextSize);
        Assert.AreEqual(0, configured.GpuLayerCount);
        Assert.AreEqual(512, configured.BatchSize);
        Assert.AreEqual(128, configured.MicroBatchSize);
        Assert.AreEqual(new LLamaRerankingOptions(), original);
    }

    [TestMethod]
    public void RequestOptions_DefaultToAllCandidatesNativeScoresAndProfileInstruction()
    {
        RerankOptions options = new();
        RerankOptions clone = options.Clone();

        Assert.AreNotSame(options, clone);
        Assert.IsNull(clone.TopN);
        Assert.IsFalse(clone.NormalizeScores);
        Assert.IsNull(clone.Instruction);
        Assert.IsNull(clone.AdditionalProperties);
    }

    [TestMethod]
    public void RequestOptions_CloneCopiesTypedValuesAndDictionaryButSharesDictionaryValues()
    {
        List<string> extensionValue = ["original"];
        RerankOptions original = new()
        {
            TopN = 2,
            NormalizeScores = true,
            Instruction = "Find related documents.",
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["custom.data"] = extensionValue,
                ["custom.null"] = null
            }
        };

        RerankOptions clone = original.Clone();

        Assert.AreNotSame(original, clone);
        Assert.AreEqual(2, clone.TopN);
        Assert.IsTrue(clone.NormalizeScores);
        Assert.AreEqual("Find related documents.", clone.Instruction);
        Assert.IsNotNull(clone.AdditionalProperties);
        Assert.AreNotSame(original.AdditionalProperties, clone.AdditionalProperties);
        Assert.HasCount(2, clone.AdditionalProperties);
        Assert.AreSame(extensionValue, clone.AdditionalProperties["custom.data"]);
        Assert.IsTrue(clone.AdditionalProperties.ContainsKey("custom.null"));
        Assert.IsNull(clone.AdditionalProperties["custom.null"]);

        clone.TopN = 1;
        clone.NormalizeScores = false;
        clone.Instruction = "Changed instruction.";
        clone.AdditionalProperties["custom.data"] = new object();
        clone.AdditionalProperties["clone.only"] = true;
        original.AdditionalProperties!["original.only"] = true;

        Assert.AreEqual(2, original.TopN);
        Assert.IsTrue(original.NormalizeScores);
        Assert.AreEqual("Find related documents.", original.Instruction);
        Assert.AreSame(extensionValue, original.AdditionalProperties["custom.data"]);
        Assert.IsFalse(original.AdditionalProperties.ContainsKey("clone.only"));
        Assert.IsFalse(clone.AdditionalProperties.ContainsKey("original.only"));
    }

    [TestMethod]
    public void RequestOptions_ClonePreservesAnEmptyAdditionalPropertiesDictionary()
    {
        RerankOptions original = new() { AdditionalProperties = new AdditionalPropertiesDictionary() };

        RerankOptions clone = original.Clone();

        Assert.IsNotNull(clone.AdditionalProperties);
        Assert.AreNotSame(original.AdditionalProperties, clone.AdditionalProperties);
        Assert.HasCount(0, clone.AdditionalProperties);
    }

    [TestMethod]
    [DataRow(0, 0f)]
    [DataRow(1, -12.5f)]
    [DataRow(int.MaxValue, float.MaxValue)]
    [DataRow(2, float.MinValue)]
    public void Result_PreservesNonnegativeIndexAndFiniteScore(int index, float score)
    {
        RerankResult result = new(index, score);

        Assert.AreEqual(index, result.Index);
        Assert.AreEqual(score, result.Score);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void Result_RejectsNegativeIndex(int index)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RerankResult(index, 1f));

        Assert.AreEqual("index", exception.ParamName);
    }

    [TestMethod]
    [DataRow(float.NaN)]
    [DataRow(float.PositiveInfinity)]
    [DataRow(float.NegativeInfinity)]
    public void Result_RejectsNonfiniteScore(float score)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RerankResult(0, score));

        Assert.AreEqual("score", exception.ParamName);
    }

    [TestMethod]
    public void Response_SnapshotsResultOrderAndCannotBeMutatedThroughListInterface()
    {
        RerankResult first = new(2, 10f);
        RerankResult second = new(0, -2f);
        List<RerankResult> source = [first, second];
        RerankResponse response = new(source);

        source.Reverse();
        source.Clear();
        source.Add(new RerankResult(1, 99f));

        CollectionAssert.AreEqual(new[] { first, second }, response.Results.ToArray());
        IList<RerankResult> list = (IList<RerankResult>)response.Results;
        Assert.IsTrue(list.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => list[0] = new RerankResult(3, 0f));
        Assert.ThrowsExactly<NotSupportedException>(() => list.Add(new RerankResult(4, 0f)));
        Assert.ThrowsExactly<NotSupportedException>(() => list.Clear());
    }

    [TestMethod]
    public void Response_EnumeratesResultsOnceAndPreservesSuppliedOrderWithoutScoring()
    {
        int enumerationCount = 0;
        IEnumerable<RerankResult> GetResults()
        {
            enumerationCount++;
            if (enumerationCount > 1)
            {
                throw new InvalidOperationException("The results may only be enumerated once.");
            }

            yield return new RerankResult(1, -1f);
            yield return new RerankResult(0, 10f);
        }

        RerankResponse response = new(GetResults());

        Assert.AreEqual(1, enumerationCount);
        CollectionAssert.AreEqual(new[] { 1, 0 }, response.Results.Select(result => result.Index).ToArray());
        CollectionAssert.AreEqual(new[] { -1f, 10f }, response.Results.Select(result => result.Score).ToArray());
        Assert.AreEqual(1, enumerationCount);
    }

    [TestMethod]
    public void Response_AcceptsEmptyResultsAndDefaultsToUnnormalizedLogits()
    {
        RerankResponse response = new(Array.Empty<RerankResult>());

        Assert.HasCount(0, response.Results);
        Assert.AreEqual(RerankScoreKind.Logit, response.ScoreKind);
        Assert.IsFalse(response.IsNormalized);
        Assert.IsNull(response.ModelId);
        Assert.IsNull(response.Usage);
        Assert.IsNull(response.AdditionalProperties);
        Assert.IsNull(response.RawRepresentation);
    }

    [TestMethod]
    public void Response_RejectsNullResultsCollection()
    {
        ArgumentNullException exception = Assert.ThrowsExactly<ArgumentNullException>(() => new RerankResponse(null!));

        Assert.AreEqual("results", exception.ParamName);
    }

    [TestMethod]
    public void Response_RejectsNullResultAndIdentifiesItsPosition()
    {
        ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(
            () => new RerankResponse(new RerankResult[] { new(4, 1f), null! }));

        Assert.AreEqual("results", exception.ParamName);
        StringAssert.Contains(exception.Message, "index 1");
    }

    [TestMethod]
    public void Response_MetadataIsSettableAndScoreKindDescribesReturnedValues()
    {
        RerankResult result = new(0, 0.75f);
        UsageDetails usage = new() { InputTokenCount = 12, OutputTokenCount = 0, TotalTokenCount = 12 };
        AdditionalPropertiesDictionary properties = new() { ["provider.data"] = "value" };
        object raw = new();
        RerankResponse response = new([result])
        {
            ModelId = "model",
            ScoreKind = RerankScoreKind.Probability,
            Usage = usage,
            AdditionalProperties = properties,
            RawRepresentation = raw
        };

        Assert.IsTrue(response.IsNormalized);
        Assert.AreSame(result, response.Results[0]);
        Assert.AreEqual(0.75f, response.Results[0].Score);
        Assert.AreEqual("model", response.ModelId);
        Assert.AreSame(usage, response.Usage);
        Assert.AreSame(properties, response.AdditionalProperties);
        Assert.AreSame(raw, response.RawRepresentation);

        response.ScoreKind = RerankScoreKind.Logit;
        Assert.IsFalse(response.IsNormalized);
        Assert.AreEqual(0.75f, response.Results[0].Score);
    }

    [TestMethod]
    public void Metadata_DefaultsToUnknownProviderAndModel()
    {
        RerankerMetadata metadata = new();

        Assert.IsNull(metadata.ProviderName);
        Assert.IsNull(metadata.ProviderUri);
        Assert.IsNull(metadata.DefaultModelId);
    }

    [TestMethod]
    public void Metadata_PreservesProviderUriAndModelIdentifier()
    {
        Uri uri = new("https://example.com/rerank");
        RerankerMetadata metadata = new("Provider", uri, " models/Model-ID ");
        RerankerMetadata localMetadata = new(providerName: "LLama", defaultModelId: "local-model");

        Assert.AreEqual("Provider", metadata.ProviderName);
        Assert.AreSame(uri, metadata.ProviderUri);
        Assert.AreEqual(" models/Model-ID ", metadata.DefaultModelId);
        Assert.AreEqual("LLama", localMetadata.ProviderName);
        Assert.IsNull(localMetadata.ProviderUri);
        Assert.AreEqual("local-model", localMetadata.DefaultModelId);
    }

    [TestMethod]
    public void ModelOperations_PreserveNumericValuesAndFlags()
    {
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 4 },
            Enum.GetValues<ModelOperations>().Select(operation => (int)operation).ToArray());
        ModelOperations combined = ModelOperations.Chat | ModelOperations.Embeddings | ModelOperations.Reranking;
        Assert.AreEqual(7, (int)combined);
        Assert.IsTrue(typeof(ModelOperations).IsDefined(typeof(FlagsAttribute), false));
    }

    [TestMethod]
    public async Task ScalarModality_IsAdditiveAndPreservesExistingNumericValues()
    {
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 4, 8, 16, 32, 64, 128 },
            Enum.GetValues<Modalities>().Select(modality => (int)modality).ToArray());
        Modalities legacy = Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video |
            Modalities.Pdf | Modalities.File | Modalities.Vector;
        Assert.AreEqual(127, (int)legacy);
        Assert.IsFalse(legacy.HasFlag(Modalities.Scalar));
        Assert.IsTrue((Modalities.Text | Modalities.Scalar).HasFlag(Modalities.Scalar));
        Assert.IsTrue(typeof(Modalities).IsDefined(typeof(FlagsAttribute), false));
    }

    // Implements only the original required provider members, checking source compatibility.
    private sealed class LegacyModelProvider : IModelProvider
    {
        public Provider Type => Provider.OpenAI;
        public Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ModelInfo>>(Array.AsReadOnly<ModelInfo>([]));
        }
        public IChatClient GetChatClient(ModelInfo modelInfo) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
