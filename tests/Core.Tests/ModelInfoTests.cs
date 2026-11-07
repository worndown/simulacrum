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
                ModelPublishers.OpenAI,
                "gpt-5",
                "GPT-5",
                4096,
                8192,
                Features.None,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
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
            Assert.AreEqual(ModelPublishers.OpenAI, modelInfo.Publisher);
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
                ModelPublishers.Anthropic,
                "claude-3",
                "Claude 3",
                2048,
                4096,
                Features.Functions,
                Modalities.Text,
                Modalities.Text,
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
                    ModelPublishers.OpenAI,
                    "gpt-5",
                    "GPT-5",
                    0,
                    8192,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text));
        }

        [TestMethod]
        public void Constructor_WithNegativeMaxTokens_ThrowsException()
        {
            // Arrange & Act
            _ = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ModelInfo(
                    ModelPublishers.OpenAI,
                    "gpt-4",
                    "GPT-4",
                    -100,
                    8192,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text));
        }

        [TestMethod]
        public void Constructor_WithZeroContextLength_ThrowsException()
        {
            // Arrange & Act
            _ = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ModelInfo(
                    ModelPublishers.OpenAI,
                    "gpt-4",
                    "GPT-4",
                    4096,
                    0,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text));
        }

        [TestMethod]
        public void Constructor_WithNegativeContextLength_ThrowsException()
        {
            // Arrange & Act
            _ = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ModelInfo(
                    ModelPublishers.OpenAI,
                    "gpt-4",
                    "GPT-4",
                    4096,
                    -100,
                    Features.None,
                    Modalities.Text,
                    Modalities.Text));
        }

        #endregion

        #region Equality Tests

        [TestMethod]
        public void Equals_SamePublisherAndId_ReturnsTrue()
        {
            // Arrange
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image);

            // Act & Assert
            Assert.IsTrue(model1.Equals(model2));
            Assert.IsTrue(model2.Equals(model1));
        }

        [TestMethod]
        public void Equals_DifferentPublisher_ReturnsFalse()
        {
            // Arrange
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.Anthropic, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);

            // Act & Assert
            Assert.IsFalse(model1.Equals(model2));
        }

        [TestMethod]
        public void Equals_DifferentId_ReturnsFalse()
        {
            // Arrange
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-3.5", "GPT-3.5", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);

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
        public void Equals_AsIModelInfo_SamePublisherAndId_ReturnsTrue()
        {
            // Arrange
            IModelInfo model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            IModelInfo model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions,
                Modalities.Image, Modalities.Image);

            // Act & Assert
            Assert.IsTrue(model1.Equals(model2));
        }

        [TestMethod]
        public void EqualsOperator_SamePublisherAndId_ReturnsTrue()
        {
            // Arrange
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions,
                Modalities.Image, Modalities.Image);

            // Act & Assert
            Assert.IsTrue(model1 == model2);
            Assert.IsFalse(model1 != model2);
        }

        [TestMethod]
        public void EqualsOperator_DifferentPublisherOrId_ReturnsFalse()
        {
            // Arrange
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.Anthropic, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);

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
        public void Identity_UsesCaseInsensitivePublisherAndOrdinalIdAcrossImplementations()
        {
            IModelInfo model = new ModelInfo("OpenAI", "model", "Model", 1024, 8192, Features.None, Modalities.Text, Modalities.Text);
            IModelInfo external = new TestModelInfo("OPENAI", "model", "External", 2048, 4096, Features.Functions, Modalities.Image, Modalities.Text);
            IModelInfo differentId = new ModelInfo("openai", "MODEL", "Model", 1024, 8192, Features.None, Modalities.Text, Modalities.Text);
            Assert.IsTrue(model.Equals(external));
            Assert.AreEqual(ModelInfoEqualityComparer.Instance.GetHashCode(model), ModelInfoEqualityComparer.Instance.GetHashCode(external));
            Assert.IsFalse(model.Equals(differentId));
        }

        [TestMethod]
        public void GetHashCode_SamePublisherAndId_ReturnsSameHashCode()
        {
            // Arrange
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image);

            // Act
            var hash1 = model1.GetHashCode();
            var hash2 = model2.GetHashCode();

            // Assert
            Assert.AreEqual(hash1, hash2);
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
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4 Different", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image);
            var model3 = new ModelInfo(ModelPublishers.Anthropic, "claude-3", "Claude 3", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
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
            var model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            var model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "Different Name", 2048, 4096, Features.Functions, Modalities.Image,
                Modalities.Image);
            var model3 = new ModelInfo(ModelPublishers.Anthropic, "claude-3", "Claude 3", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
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
            IModelInfo model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            IModelInfo model2 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4 Different", 2048, 4096, Features.Functions,
                Modalities.Image, Modalities.Image);
            IModelInfo model3 = new ModelInfo(ModelPublishers.Anthropic, "claude-3", "Claude 3", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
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
        public void ModelInfoEqualityComparer_Equals_SamePublisherAndIdAcrossImplementations_ReturnsTrue()
        {
            // Arrange
            IModelInfo model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            IModelInfo model2 = new TestModelInfo(
                ModelPublishers.OpenAI,
                "gpt-4",
                "GPT-4 Stub",
                2048,
                4096,
                Features.Functions,
                Modalities.Image,
                Modalities.Image);

            // Act
            var result = ModelInfoEqualityComparer.Instance.Equals(model1, model2);

            // Assert
            Assert.IsTrue(result);
        }

        [TestMethod]
        public void ModelInfoEqualityComparer_Equals_DifferentPublisherOrId_ReturnsFalse()
        {
            // Arrange
            IModelInfo model1 = new TestModelInfo(
                ModelPublishers.OpenAI,
                "gpt-4",
                "GPT-4",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text);
            IModelInfo model2 = new TestModelInfo(
                ModelPublishers.Anthropic,
                "gpt-4",
                "GPT-4",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text);
            IModelInfo model3 = new TestModelInfo(
                ModelPublishers.OpenAI,
                "gpt-3.5",
                "GPT-3.5",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text);

            // Act & Assert
            Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(model1, model2));
            Assert.IsFalse(ModelInfoEqualityComparer.Instance.Equals(model1, model3));
        }

        [TestMethod]
        public void ModelInfoEqualityComparer_GetHashCode_SamePublisherAndId_ReturnsSameHashCode()
        {
            // Arrange
            IModelInfo model1 = new ModelInfo(ModelPublishers.OpenAI, "gpt-4", "GPT-4", 4096, 8192, Features.None, Modalities.Text,
                Modalities.Text);
            IModelInfo model2 = new TestModelInfo(
                ModelPublishers.OpenAI,
                "gpt-4",
                "Different Name",
                2048,
                4096,
                Features.Functions,
                Modalities.Image,
                Modalities.Image);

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
                ModelPublishers.OpenAI,
                "gpt-5",
                "GPT-5",
                4096,
                8192,
                Features.None,
                Modalities.Text,
                Modalities.Text,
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
                ModelPublishers.OpenAI,
                "gpt-5-vision",
                "GPT-5 Vision",
                4096,
                8192,
                Features.None,
                multiModal,
                Modalities.Text | Modalities.Image,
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
                string publisher,
                string id,
                string name,
                int maxTokens,
                int contextLength,
                Features features,
                Modalities inputModality,
                Modalities outputModality,
                IReadOnlyDictionary<string, object>? properties = null,
                ReasoningCapabilities? reasoning = null)
            {
                this.Publisher = publisher;
                this.Id = id;
                this.Name = name;
                this.MaxTokens = maxTokens;
                this.ContextLength = contextLength;
                this.Features = features;
                this.InputModality = inputModality;
                this.OutputModality = outputModality;
                this.Properties = properties;
                this.Reasoning = reasoning ?? ReasoningCapabilities.None;
            }

            public string Publisher { get; }

            public string Name { get; }

            public string Id { get; }

            public int MaxTokens { get; }

            public int ContextLength { get; }

            public Features Features { get; }

            public Modalities InputModality { get; }

            public Modalities OutputModality { get; }

            public IReadOnlyDictionary<string, object>? Properties { get; }

            public ReasoningCapabilities Reasoning { get; }

            public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);
        }
    }
}
