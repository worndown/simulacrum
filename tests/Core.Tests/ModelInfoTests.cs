using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelInfoTests
{
    [TestMethod]
    public void MinimalRecord_PreservesExactIdAndUnknownMetadata()
    {
        ModelInfo model = new(" models/Case-Sensitive-ID ");
        Assert.AreEqual(" models/Case-Sensitive-ID ", model.Id);
        Assert.AreEqual(model.Id, model.Name);
        Assert.IsNull(model.Publisher);
        Assert.IsNull(model.ContextLength);
        Assert.IsNull(model.MaxOutputTokens);
        Assert.IsNull(model.InputModality);
        Assert.IsNull(model.OutputModality);
        Assert.IsNull(model.Embedding);
        Assert.IsNull(model.Reranking);
        Assert.IsNull(model.Properties);
        Assert.IsNull(model.SupportedChatProtocols);
        Assert.IsNull(model.Reasoning.IsSupported);
        Assert.IsNull(model.Reasoning.CanDisable);
        Assert.IsNull(model.Reasoning.MinimalReasoning);
        Assert.IsNull(model.Reasoning.MaxReasoning);
        Assert.IsNull(model.Reasoning.SupportedEfforts?.ToArray());
        Assert.AreEqual(model, model with { });
        Assert.AreEqual(model.Name, (model with { Id = "changed" }).Name);
        Assert.IsNull((model with { ContextLength = 1024 } with { ContextLength = null }).ContextLength);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("\t\r\n")]
    public void BlankIds_AreRejectedByConstructionInitializationAndCopies(string? id)
    {
        Assert.Throws<ArgumentException>(() => new ModelInfo(id!));
        Assert.Throws<ArgumentException>(() => new ModelInfo("valid") { Id = id! });
        ModelInfo model = new("valid");
        Assert.Throws<ArgumentException>(() => model with { Id = id! });
        Assert.AreEqual("valid", model.Id);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void NonpositiveLimitsAndDimensions_AreRejectedInInitializersAndCopies(int value)
    {
        ModelInfo model = new("valid");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ModelInfo("valid") { ContextLength = value });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ModelInfo("valid") { MaxOutputTokens = value });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => model with { ContextLength = value });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => model with { MaxOutputTokens = value });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new EmbeddingModelDetails { DefaultDimensions = value });
        EmbeddingModelDetails embedding = new() { DefaultDimensions = 384 };
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => embedding with { DefaultDimensions = value });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => model with { Embedding = new() { DefaultDimensions = value } });
        Assert.IsNull(model.ContextLength);
        Assert.AreEqual(384, embedding.DefaultDimensions);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(true)]
    [DataRow(false)]
    public void OperationSupport_IsIndependentForEveryFlag(bool? support)
    {
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings, ModelOperations.Reranking })
        {
            ModelCapabilities capabilities = operation switch
            {
                ModelOperations.Chat => new() { Chat = support },
                ModelOperations.Embeddings => new() { Embeddings = support },
                _ => new() { Reranking = support }
            };
            ModelInfo model = new("model") { Capabilities = capabilities };
            Assert.AreEqual(support, model.Supports(operation));
            foreach (ModelOperations other in new[] { ModelOperations.Chat, ModelOperations.Embeddings, ModelOperations.Reranking }.Where(other => other != operation))
            {
                Assert.IsNull(model.Supports(other));
            }
            Assert.IsNull(model.Capabilities.Functions);
        }
        ModelInfo combined = new("combined") { Capabilities = new() { Chat = true, Embeddings = true, Reranking = false, Functions = support } };
        Assert.IsTrue(combined.Supports(ModelOperations.Chat) == true);
        Assert.IsTrue(combined.Supports(ModelOperations.Embeddings) == true);
        Assert.IsTrue(combined.Supports(ModelOperations.Reranking) == false);
        Assert.IsNull(combined.Embedding);
        Assert.AreEqual(support, combined.Capabilities.Functions);
        ModelInfo detailsOnly = new("details") { Embedding = new(), Reranking = new(), SupportedChatProtocols = [ChatProtocol.Messages] };
        Assert.IsNull(detailsOnly.Supports(ModelOperations.Chat));
        Assert.IsNull(detailsOnly.Supports(ModelOperations.Embeddings));
        Assert.IsNull(detailsOnly.Supports(ModelOperations.Reranking));
    }

    [TestMethod]
    [DataRow(ModelOperations.None)]
    [DataRow(ModelOperations.Chat | ModelOperations.Embeddings)]
    [DataRow((ModelOperations)8)]
    public void Supports_RejectsQueriesThatAreNotIndividualOperations(ModelOperations operation)
        => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ModelInfo("model").Supports(operation));

    [TestMethod]
    public void Collections_AreRecursivelySnapshottedAndCopiesLeaveCatalogUnchanged()
    {
        List<ChatProtocol> protocols = [ChatProtocol.Responses];
        List<ReasoningEffort> efforts = [ReasoningEffort.Low];
        string[] tags = ["original"];
        List<int> widths = [384];
        Dictionary<string, object> nested = new() { ["tags"] = tags, ["widths"] = widths };
        Dictionary<string, object> properties = new() { ["nested"] = nested, ["path"] = "original.gguf" };
        ModelInfo model = new("same-id") { SupportedChatProtocols = protocols, Reasoning = new() { SupportedEfforts = efforts }, Properties = properties };
        IReadOnlyList<ModelInfo> catalog = ModelCatalogSnapshot.Create([model, model with { Name = "second" }, new("last")]);
        protocols.Clear(); efforts.Clear(); tags[0] = "changed"; widths.Clear(); nested.Clear(); properties.Clear();
        Assert.AreEqual(ChatProtocol.Responses, model.SupportedChatProtocols![0]);
        Assert.AreEqual(ReasoningEffort.Low, model.Reasoning.SupportedEfforts![0]);
        IReadOnlyDictionary<string, object> saved = (IReadOnlyDictionary<string, object>)model.Properties!["nested"];
        Assert.AreEqual("original", ((IReadOnlyList<string>)saved["tags"])[0]);
        Assert.AreEqual(384, ((IReadOnlyList<int>)saved["widths"])[0]);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)saved["tags"])[0] = "changed");
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)model.Properties)["path"] = "changed");
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ReasoningEffort>)model.Reasoning.SupportedEfforts)[0] = ReasoningEffort.High);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ChatProtocol>)model.SupportedChatProtocols).Clear());
        ModelInfo annotated = model with { ContextLength = 8192, Embedding = new() { DefaultDimensions = 384, SupportsDimensionReduction = true }, Properties = new Dictionary<string, object> { ["path"] = "copy.gguf" }, SupportedChatProtocols = [], Reasoning = model.Reasoning with { SupportedEfforts = [] } };
        Assert.IsNull(catalog[0].ContextLength);
        Assert.IsNull(catalog[0].Embedding);
        Assert.AreEqual("original.gguf", catalog[0].Properties!["path"]);
        Assert.AreEqual(8192, annotated.ContextLength);
        CollectionAssert.AreEqual(new[] { "same-id", "same-id", "last" }, catalog.Select(entry => entry.Id).ToArray());
        Assert.AreEqual("second", catalog[1].Name);
        Assert.AreEqual(1, catalog[0].Reasoning.SupportedEfforts!.Count);
        Assert.HasCount(0, annotated.Reasoning.SupportedEfforts!);
    }

    [TestMethod]
    public void EffortsAndDetails_DistinguishUnknownAndEmptyAndRoundTripNulls()
    {
        ReasoningCapabilities unknown = new();
        ReasoningCapabilities empty = unknown with { SupportedEfforts = [] };
        Assert.IsNull(unknown.SupportedEfforts);
        Assert.HasCount(0, empty.SupportedEfforts!);
        Assert.IsNull((empty with { SupportedEfforts = null }).SupportedEfforts);
        ModelInfo model = new("model") { Embedding = new(), Reranking = new() };
        Assert.IsNull(model.Embedding.DefaultDimensions);
        Assert.IsNull(model.Embedding.SupportsDimensionReduction);
        Assert.IsNull(model.Reranking.ScoreKind);
        Assert.IsNull((new EmbeddingModelDetails { DefaultDimensions = 384 } with { DefaultDimensions = null }).DefaultDimensions);
        Assert.IsNull((new ModelInfo("model") { MaxOutputTokens = 128 } with { MaxOutputTokens = null }).MaxOutputTokens);
    }

    [TestMethod]
    public void ReadOnlyViewsAndCopyInitializers_DoNotRetainCallerOwnedStorage()
    {
        List<ChatProtocol> protocols = [ChatProtocol.Messages];
        List<ReasoningEffort> efforts = [ReasoningEffort.High];
        Dictionary<string, object> metadata = new(StringComparer.OrdinalIgnoreCase) { ["Path"] = "first.gguf" };
        ModelInfo original = new("model");
        ModelInfo copy = original with
        {
            SupportedChatProtocols = protocols.AsReadOnly(),
            Reasoning = original.Reasoning with { SupportedEfforts = efforts.AsReadOnly() },
            Properties = metadata
        };
        protocols[0] = ChatProtocol.Responses;
        efforts[0] = ReasoningEffort.Low;
        metadata["Path"] = "changed.gguf";
        Assert.AreEqual(ChatProtocol.Messages, copy.SupportedChatProtocols![0]);
        Assert.AreEqual(ReasoningEffort.High, copy.Reasoning.SupportedEfforts![0]);
        Assert.AreEqual("first.gguf", copy.Properties!["path"]);
        Assert.IsNull(original.Properties);
        Assert.IsNull(original.SupportedChatProtocols);
        Assert.IsNull(original.Reasoning.SupportedEfforts);
    }

    [TestMethod]
    public void RecordEquality_IncludesAnnotationsAndIdentityComparerUsesOnlyPublisherAndExactId()
    {
        ModelInfo model = new("Case-ID") { Publisher = "Publisher" };
        ModelInfo annotated = model with { ContextLength = 4096 };
        Assert.AreEqual(model, model with { });
        Assert.AreNotEqual(model, annotated);
        Assert.IsTrue(ModelInfoEqualityComparer.Instance.Equals(model, annotated));
        ModelInfo differentlyCased = annotated with { Publisher = "PUBLISHER" };
        Assert.AreNotEqual(annotated, differentlyCased);
        Assert.IsTrue(ModelInfoEqualityComparer.Instance.Equals(model, differentlyCased));
        Assert.AreEqual(ModelInfoEqualityComparer.Instance.GetHashCode(model), ModelInfoEqualityComparer.Instance.GetHashCode(differentlyCased));
        Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(model, model with { Id = "case-id" }));
        ModelInfo absentPublisher = new("Case-ID");
        Assert.IsTrue(ModelInfoEqualityComparer.Instance.Equals(absentPublisher, absentPublisher with { Name = "annotation" }));
        Assert.AreEqual(ModelInfoEqualityComparer.Instance.GetHashCode(absentPublisher), ModelInfoEqualityComparer.Instance.GetHashCode(absentPublisher with { Name = "annotation" }));
        Assert.IsTrue(ModelInfoEqualityComparer.Instance.Equals(null, null));
        Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(model, null));
        Assert.ThrowsExactly<ArgumentNullException>(() => ModelInfoEqualityComparer.Instance.GetHashCode(null!));
        HashSet<ModelInfo> identities = new(ModelInfoEqualityComparer.Instance) { model, annotated, differentlyCased };
        Assert.HasCount(1, identities);
    }
}
