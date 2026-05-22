namespace Simulacrum.AI.Tests
{
    /// <summary>
    /// Unit tests for the ModelInfo class.
    /// </summary>
    [TestClass]
    public sealed class ModelInfoTests
    {
        private ModelInfo CreateDefaultModelInfo() =>
            new(
                Provider.OpenAI,
                "gpt-5",
                "GPT-5",
                4096,
                8192,
                Features.None,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch,
                new Dictionary<string, object> { { "version", "1.0" } }
            );

        #region Constructor Tests

        [TestMethod]
        public void Constructor_WithValidParameters_CreatesInstance()
        {
            // Arrange & Act
            var modelInfo = this.CreateDefaultModelInfo();

            // Assert
            Assert.IsNotNull(modelInfo);
            Assert.AreEqual(Provider.OpenAI, modelInfo.Provider);
            Assert.AreEqual("gpt-5", modelInfo.Id);
            Assert.AreEqual("GPT-5", modelInfo.Name);
            Assert.AreEqual(4096, modelInfo.MaxTokens);
            Assert.AreEqual(8192, modelInfo.ContextLength);
            Assert.AreEqual(Features.None, modelInfo.Features);
            Assert.AreEqual(Modalities.Text | Modalities.Image, modelInfo.InputModality);
            Assert.AreEqual(Modalities.Text, modelInfo.OutputModality);
            Assert.IsNotNull(modelInfo.Properties);
        }

        [TestMethod]
        public void Constructor_WithNullProperties_CreatesInstance()
        {
            // Arrange & Act
            var modelInfo = new ModelInfo(
                Provider.Anthropic,
                "claude-3",
                "Claude 3",
                2048,
                4096,
                Features.Functions,
                Modalities.Text,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch,
                null
            );

            // Assert
            Assert.IsNotNull(modelInfo);
            Assert.IsNull(modelInfo.Properties);
        }

        [TestMethod]
        public void Constructor_WithZeroMaxTokens_ThrowsException()
        {
            // Arrange & Act
            _ = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ModelInfo(
                    Provider.OpenAI,
                    "gpt-5",
                    "GPT-5",
                    0,
                    8192,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text,
                    HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration));
        }

        [TestMethod]
        public void Constructor_WithNegativeMaxTokens_ThrowsException()
        {
            // Arrange & Act
            _ = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ModelInfo(
                    Provider.OpenAI,
                    "gpt-4",
                    "GPT-4",
                    -100,
                    8192,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text,
                    HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration));
        }

        [TestMethod]
        public void Constructor_WithZeroContextLength_ThrowsException()
        {
            // Arrange & Act
            _ = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ModelInfo(
                    Provider.OpenAI,
                    "gpt-4",
                    "GPT-4",
                    4096,
                    0,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text,
                    HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration));
        }

        [TestMethod]
        public void Constructor_WithNegativeContextLength_ThrowsException()
        {
            // Arrange & Act
            _ = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ModelInfo(
                    Provider.OpenAI,
                    "gpt-4",
                    "GPT-4",
                    4096,
                    -100,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text,
                    HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration));
        }

        #endregion

        #region Equality Tests

        [TestMethod]
        public void Equals_SameProviderAndId_ReturnsTrue()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration);
            var model2 = new ModelInfo(Provider.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image, HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration);

            // Act & Assert
            Assert.IsTrue(model1.Equals(model2));
            Assert.IsTrue(model2.Equals(model1));
        }

        [TestMethod]
        public void Equals_DifferentProvider_ReturnsFalse()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration);
            var model2 = new ModelInfo(Provider.Azure, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration);

            // Act & Assert
            Assert.IsFalse(model1.Equals(model2));
        }

        [TestMethod]
        public void Equals_DifferentId_ReturnsFalse()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model2 = new ModelInfo(Provider.OpenAI, "gpt-3.5", "GPT-3.5", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);

            // Act & Assert
            Assert.IsFalse(model1.Equals(model2));
        }

        [TestMethod]
        public void Equals_WithNull_ReturnsFalse()
        {
            // Arrange
            var model = this.CreateDefaultModelInfo();

            // Act & Assert
            Assert.IsFalse(model.Equals(null));
            Assert.IsFalse(model.Equals((IModelInfo?)null));
            Assert.IsFalse(model.Equals((object?)null));
        }

        [TestMethod]
        public void Equals_SameReference_ReturnsTrue()
        {
            // Arrange
            var model = this.CreateDefaultModelInfo();

            // Act & Assert
            Assert.IsTrue(model.Equals(model));
            Assert.IsTrue(model.Equals((IModelInfo)model));
            Assert.IsTrue(model.Equals((object)model));
        }

        [TestMethod]
        public void Equals_AsIModelInfo_SameProviderAndId_ReturnsTrue()
        {
            // Arrange
            IModelInfo model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            IModelInfo model2 = new ModelInfo(Provider.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions,
                Modalities.Image, Modalities.Image, HostedTools.WebSearch);

            // Act & Assert
            Assert.IsTrue(model1.Equals(model2));
        }

        [TestMethod]
        public void EqualsOperator_SameProviderAndId_ReturnsTrue()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model2 = new ModelInfo(Provider.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions,
                Modalities.Image, Modalities.Image, HostedTools.WebSearch);

            // Act & Assert
            Assert.IsTrue(model1 == model2);
            Assert.IsFalse(model1 != model2);
        }

        [TestMethod]
        public void EqualsOperator_DifferentProviderOrId_ReturnsFalse()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model2 = new ModelInfo(Provider.Azure, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);

            // Act & Assert
            Assert.IsFalse(model1 == model2);
            Assert.IsTrue(model1 != model2);
        }

        [TestMethod]
        public void EqualsOperator_WithNull_HandlesNullsCorrectly()
        {
            // Arrange
            var model = this.CreateDefaultModelInfo();
            ModelInfo? nullModel = null;

            // Act & Assert
            Assert.IsFalse(model == nullModel);
            Assert.IsTrue(model != nullModel);
            Assert.IsFalse(nullModel != null);
            Assert.IsTrue(nullModel == null);
        }

        #endregion

        #region HashCode Tests

        [TestMethod]
        public void GetHashCode_SameProviderAndId_ReturnsSameHashCode()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model2 = new ModelInfo(Provider.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image, HostedTools.None);

            // Act
            var hash1 = model1.GetHashCode();
            var hash2 = model2.GetHashCode();

            // Assert
            Assert.AreEqual(hash1, hash2);
        }

        [TestMethod]
        public void GetHashCode_DifferentProviderOrId_ReturnsDifferentHashCode()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model2 = new ModelInfo(Provider.OpenAI, "gpt-3.5", "GPT-3.5", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model3 = new ModelInfo(Provider.Azure, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);

            // Act
            var hash1 = model1.GetHashCode();
            var hash2 = model2.GetHashCode();
            var hash3 = model3.GetHashCode();

            // Assert
            Assert.AreNotEqual(hash1, hash2);
            Assert.AreNotEqual(hash1, hash3);
        }

        [TestMethod]
        public void GetHashCode_ConsistentAcrossMultipleCalls()
        {
            // Arrange
            var model = this.CreateDefaultModelInfo();

            // Act
            var hash1 = model.GetHashCode();
            var hash2 = model.GetHashCode();
            var hash3 = model.GetHashCode();

            // Assert
            Assert.AreEqual(hash1, hash2);
            Assert.AreEqual(hash2, hash3);
        }

        #endregion

        #region Dictionary and Collection Tests

        [TestMethod]
        public void Dictionary_CanUseAsKey()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model2 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4 Different", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image, HostedTools.None);
            var model3 = new ModelInfo(Provider.Anthropic, "claude-3", "Claude 3", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var dict = new Dictionary<ModelInfo, string>();

            // Act
            dict[model1] = "First";
            dict[model2] = "Second"; // Should replace First because they're equal
            dict[model3] = "Third";

            // Assert
            Assert.HasCount(2, dict);
            Assert.AreEqual("Second", dict[model1]);
            Assert.AreEqual("Second", dict[model2]);
            Assert.AreEqual("Third", dict[model3]);
        }

        [TestMethod]
        public void HashSet_TreatsEqualModelsAsSame()
        {
            // Arrange
            var model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var model2 = new ModelInfo(Provider.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image, HostedTools.None);
            var model3 = new ModelInfo(Provider.Anthropic, "claude-3", "Claude 3", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var hashSet = new HashSet<ModelInfo>();

            // Act
            hashSet.Add(model1);
            hashSet.Add(model2); // Should not be added because it equals model1
            hashSet.Add(model3);

            // Assert
            Assert.HasCount(2, hashSet);
            Assert.Contains(model1, hashSet);
            Assert.Contains(model2, hashSet);
            Assert.Contains(model3, hashSet);
        }

        [TestMethod]
        public void DictionaryOfIModelInfo_CanUseEqualityComparer()
        {
            // Arrange
            IModelInfo model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            IModelInfo model2 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4 Different", 2048, 4096, Features.Functions,
                Modalities.Image, Modalities.Image, HostedTools.WebSearch);
            IModelInfo model3 = new ModelInfo(Provider.Anthropic, "claude-3", "Claude 3", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            var dict = new Dictionary<IModelInfo, string>(ModelInfoEqualityComparer.Instance);

            // Act
            dict[model1] = "First";
            dict[model2] = "Second";
            dict[model3] = "Third";

            // Assert
            Assert.HasCount(2, dict);
            Assert.AreEqual("Second", dict[model1]);
            Assert.AreEqual("Second", dict[model2]);
            Assert.AreEqual("Third", dict[model3]);
        }

        [TestMethod]
        public void Properties_AreExposedAsReadOnlyDictionary()
        {
            // Arrange
            IModelInfo model = this.CreateDefaultModelInfo();

            // Assert
            Assert.IsNotNull(model.Properties);
            Assert.IsInstanceOfType<IReadOnlyDictionary<string, object>>(model.Properties);
            Assert.AreEqual("1.0", model.Properties["version"]);
        }

        #endregion

        #region ModelInfoEqualityComparer Tests

        [TestMethod]
        public void ModelInfoEqualityComparer_Equals_BothNull_ReturnsTrue()
        {
            // Act
            var result = ModelInfoEqualityComparer.Instance.Equals(null, null);

            // Assert
            Assert.IsTrue(result);
        }

        [TestMethod]
        public void ModelInfoEqualityComparer_Equals_OneNull_ReturnsFalse()
        {
            // Arrange
            var model = this.CreateDefaultModelInfo();

            // Act & Assert
            Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(model, null));
            Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(null, model));
        }

        [TestMethod]
        public void ModelInfoEqualityComparer_Equals_SameProviderAndIdAcrossImplementations_ReturnsTrue()
        {
            // Arrange
            IModelInfo model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            IModelInfo model2 = new TestModelInfo(
                Provider.OpenAI,
                "gpt-4",
                "GPT-4 Stub",
                2048,
                4096,
                Features.Functions,
                Modalities.Image,
                Modalities.Image,
                HostedTools.WebSearch);

            // Act
            var result = ModelInfoEqualityComparer.Instance.Equals(model1, model2);

            // Assert
            Assert.IsTrue(result);
        }

        [TestMethod]
        public void ModelInfoEqualityComparer_Equals_DifferentProviderOrId_ReturnsFalse()
        {
            // Arrange
            IModelInfo model1 = new TestModelInfo(
                Provider.OpenAI,
                "gpt-4",
                "GPT-4",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text,
                HostedTools.None);
            IModelInfo model2 = new TestModelInfo(
                Provider.Azure,
                "gpt-4",
                "GPT-4",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text,
                HostedTools.None);
            IModelInfo model3 = new TestModelInfo(
                Provider.OpenAI,
                "gpt-3.5",
                "GPT-3.5",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text,
                HostedTools.None);

            // Act & Assert
            Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(model1, model2));
            Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(model1, model3));
        }

        [TestMethod]
        public void ModelInfoEqualityComparer_GetHashCode_SameProviderAndId_ReturnsSameHashCode()
        {
            // Arrange
            IModelInfo model1 = new ModelInfo(Provider.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text, HostedTools.None);
            IModelInfo model2 = new TestModelInfo(
                Provider.OpenAI,
                "gpt-4",
                "Different Name",
                2048,
                4096,
                Features.Functions,
                Modalities.Image,
                Modalities.Image,
                HostedTools.WebSearch);

            // Act
            var hash1 = ModelInfoEqualityComparer.Instance.GetHashCode(model1);
            var hash2 = ModelInfoEqualityComparer.Instance.GetHashCode(model2);

            // Assert
            Assert.AreEqual(hash1, hash2);
        }

        [TestMethod]
        public void ModelInfoEqualityComparer_GetHashCode_WithNull_ThrowsArgumentNullException()
        {
            // Act & Assert
            _ = Assert.Throws<ArgumentNullException>(() => ModelInfoEqualityComparer.Instance.GetHashCode(null!));
        }

        #endregion

        #region Properties Tests

        [TestMethod]
        public void Properties_WithComplexObjects_StoresCorrectly()
        {
            // Arrange
            var properties = new Dictionary<string, object>
            {
                { "string", "value" },
                { "int", 42 },
                { "double", 3.14 },
                { "bool", true },
                { "nested", new Dictionary<string, object> { { "inner", "test" } } }
            };

            // Act
            var model = new ModelInfo(
                Provider.OpenAI,
                "gpt-5",
                "GPT-5",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                properties
            );

            // Assert
            Assert.AreEqual("value", model.Properties!["string"]);
            Assert.AreEqual(42, model.Properties["int"]);
            Assert.AreEqual(3.14, model.Properties["double"]);
            Assert.IsTrue((bool)model.Properties["bool"]);
            Assert.IsInstanceOfType(model.Properties["nested"], typeof(Dictionary<string, object>));
        }

        [TestMethod]
        public void Modalities_FlagsWork()
        {
            // Arrange
            var multiModal = Modalities.Text | Modalities.Image | Modalities.Audio;
            var model = new ModelInfo(
                Provider.OpenAI,
                "gpt-5-vision",
                "GPT-5 Vision",
                4096,
                8192,
                Features.None,
                multiModal,
                Modalities.Text | Modalities.Image,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                null
            );

            // Assert
            Assert.IsTrue(model.InputModality.HasFlag(Modalities.Text));
            Assert.IsTrue(model.InputModality.HasFlag(Modalities.Image));
            Assert.IsTrue(model.InputModality.HasFlag(Modalities.Audio));
            Assert.IsFalse(model.InputModality.HasFlag(Modalities.Video));
        }

        #endregion

        private sealed class TestModelInfo : IModelInfo
        {
            public TestModelInfo(
                Provider provider,
                string id,
                string name,
                int maxTokens,
                int contextLength,
                Features features,
                Modalities inputModality,
                Modalities outputModality,
                HostedTools hostedTools,
                IReadOnlyDictionary<string, object>? properties = null,
                ReasoningCapabilities? reasoning = null)
            {
                this.Provider = provider;
                this.Id = id;
                this.Name = name;
                this.MaxTokens = maxTokens;
                this.ContextLength = contextLength;
                this.Features = features;
                this.InputModality = inputModality;
                this.OutputModality = outputModality;
                this.HostedTools = hostedTools;
                this.Properties = properties;
                this.Reasoning = reasoning ?? ReasoningCapabilities.None;
            }

            public Provider Provider { get; }

            public string Name { get; }

            public string Id { get; }

            public int MaxTokens { get; }

            public int ContextLength { get; }

            public Features Features { get; }

            public Modalities InputModality { get; }

            public Modalities OutputModality { get; }

            public HostedTools HostedTools { get; }

            public IReadOnlyDictionary<string, object>? Properties { get; }

            public ReasoningCapabilities Reasoning { get; }

            public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);
        }
    }
}
