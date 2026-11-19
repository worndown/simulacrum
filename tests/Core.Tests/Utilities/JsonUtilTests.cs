using System.Text.Json;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests.Utilities
{
    /// <summary>
    /// Unit tests for the JsonUtil class.
    /// </summary>
    [TestClass]
    public sealed class JsonUtilTests
    {
        #region GetSchemaRequiredParameters Tests

        [TestMethod]
        public void GetSchemaRequiredParameters_RequiredArray_ReturnsRequiredParameterNames()
        {
            // Arrange
            using JsonDocument schemaDoc = JsonDocument.Parse(
                """
                {
                    "type": "object",
                    "properties": {
                        "query": { "type": "string" },
                        "pastDays": { "type": "integer" },
                        "sort": { "type": [ "string", "null" ] }
                    },
                    "required": [ "query", "pastDays", "sort" ]
                }
                """);

            // Act
            List<string> result = JsonUtil.GetSchemaRequiredParameters(schemaDoc.RootElement);

            // Assert
            CollectionAssert.AreEqual(new[] { "query", "pastDays", "sort" }, result);
        }

        [TestMethod]
        public void GetSchemaRequiredParameters_MissingRequiredArray_ReturnsEmptyList()
        {
            // Arrange
            using JsonDocument schemaDoc = JsonDocument.Parse(
                """
                {
                    "type": "object",
                    "properties": {
                        "date": { "type": "string" }
                    }
                }
                """);

            // Act
            List<string> result = JsonUtil.GetSchemaRequiredParameters(schemaDoc.RootElement);

            // Assert
            Assert.AreEqual(0, result.Count);
        }

        #endregion

        #region ExtractArguments Tests

        [TestMethod]
        public void ExtractArguments_EmptyString_ReturnsEmptyDictionary()
        {
            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(string.Empty);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(0, result.Count);
        }

        [TestMethod]
        public void ExtractArguments_NullString_ReturnsEmptyDictionary()
        {
            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(null!);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(0, result.Count);
        }

        [TestMethod]
        public void ExtractArguments_NullJson_ReturnsNull()
        {
            // Arrange
            string json = "null";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNull(result);
        }

        [TestMethod]
        public void ExtractArguments_EmptyObject_ReturnsEmptyDictionary()
        {
            // Arrange
            string json = "{}";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(0, result.Count);
        }

        [TestMethod]
        public void ExtractArguments_StringProperty_ReturnsCorrectValue()
        {
            // Arrange
            string json = """{"name": "John Doe"}""";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(1, result.Count);
            Assert.AreEqual("John Doe", result["name"]);
        }

        [TestMethod]
        public void ExtractArguments_NumberProperty_ReturnsDouble()
        {
            // Arrange
            string json = """{"age": 42, "price": 19.99}""";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(2, result.Count);
            Assert.AreEqual(42.0, result["age"]);
            Assert.AreEqual(19.99, result["price"]);
        }

        [TestMethod]
        public void ExtractArguments_BooleanProperties_ReturnsCorrectValues()
        {
            // Arrange
            string json = """{"isActive": true, "isDeleted": false}""";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(2, result.Count);
            Assert.AreEqual(true, result["isActive"]);
            Assert.AreEqual(false, result["isDeleted"]);
        }

        [TestMethod]
        public void ExtractArguments_NullProperty_ReturnsNull()
        {
            // Arrange
            string json = """{"value": null}""";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(1, result.Count);
            Assert.IsNull(result["value"]);
        }

        [TestMethod]
        public void ExtractArguments_ObjectProperty_ReturnsJsonElement()
        {
            // Arrange
            string json = """{"address": {"street": "123 Main St", "city": "Springfield"}}""";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(1, result.Count);
            Assert.IsInstanceOfType(result["address"], typeof(JsonElement));
            JsonElement addressElement = (JsonElement)result["address"]!;
            Assert.AreEqual(JsonValueKind.Object, addressElement.ValueKind);
            Assert.AreEqual(2, addressElement.EnumerateObject().Count());
            Assert.AreEqual("123 Main St", addressElement.GetProperty("street").GetString());
            Assert.AreEqual("Springfield", addressElement.GetProperty("city").GetString());
        }

        [TestMethod]
        public void ExtractArguments_ArrayProperty_ReturnsJsonElement()
        {
            // Arrange
            string json = """{"tags": ["dotnet", "csharp", "testing"]}""";

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(1, result.Count);
            Assert.IsInstanceOfType(result["tags"], typeof(JsonElement));
            JsonElement tagsElement = (JsonElement)result["tags"]!;
            Assert.AreEqual(JsonValueKind.Array, tagsElement.ValueKind);
            CollectionAssert.AreEqual(new[] { "dotnet", "csharp", "testing" },
                tagsElement.EnumerateArray().Select(tag => tag.GetString()).ToArray());
        }

        [TestMethod]
        public void ExtractArguments_MixedProperties_ReturnsCorrectValues()
        {
            // Arrange
            string json = """
            {
                "name": "Alice",
                "age": 30,
                "isActive": true,
                "balance": null,
                "tags": ["admin", "user"],
                "metadata": {"created": "2024-01-01"}
            }
            """;

            // Act
            IDictionary<string, object?>? result = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(result);
            Assert.AreEqual(6, result.Count);
            Assert.AreEqual("Alice", result["name"]);
            Assert.AreEqual(30.0, result["age"]);
            Assert.AreEqual(true, result["isActive"]);
            Assert.IsNull(result["balance"]);
            Assert.IsInstanceOfType(result["tags"], typeof(JsonElement));
            Assert.IsInstanceOfType(result["metadata"], typeof(JsonElement));
        }

        [TestMethod]
        public void ExtractArguments_InvalidJson_ThrowsJsonException()
        {
            // Arrange
            string json = "{invalid json}";

            try
            {
                JsonUtil.ExtractArguments(json);
            }
            catch (JsonException)
            {
                return;
            }

            Assert.Fail("Expected JsonException was not thrown.");
        }

        #endregion

        #region NormalizeArguments Tests

        [TestMethod]
        public void NormalizeArguments_SdkValues_MatchExtractArgumentsWithoutMutatingSource()
        {
            const string json = """
                {"query":"weather","count":7,"fraction":1.25,"enabled":true,"disabled":false,"empty":null,
                 "options":{"region":"US","days":[1,2]},"items":["a",{"value":false},null]}
                """;
            var sdkCall = global::Google.GenAI.Types.FunctionCall.FromJson(
                $$"""{"id":"call1","name":"lookup","args":{{json}}}""", null)!;
            Dictionary<string, object> source = sdkCall.Args!;
            Assert.IsInstanceOfType<JsonElement>(source["query"]);

            IDictionary<string, object?> normalized = JsonUtil.NormalizeArguments(source!)!;
            IDictionary<string, object?> extracted = JsonUtil.ExtractArguments(json)!;

            Assert.AreNotSame<object>(source, normalized);
            CollectionAssert.AreEqual(extracted.Keys.ToArray(), normalized.Keys.ToArray());
            foreach (string key in extracted.Keys)
            {
                if (extracted[key] is JsonElement expected)
                {
                    Assert.IsInstanceOfType<JsonElement>(normalized[key]);
                    Assert.IsTrue(JsonElement.DeepEquals(expected, (JsonElement)normalized[key]!));
                }
                else
                {
                    Assert.AreEqual(extracted[key], normalized[key], key);
                }
            }
            Assert.IsInstanceOfType<JsonElement>(source["query"]);
            Assert.IsInstanceOfType<JsonElement>(source["count"]);
            normalized["query"] = "changed";
            Assert.AreEqual("weather", ((JsonElement)source["query"]).GetString());
        }

        [TestMethod]
        public void NormalizeArguments_NestedJson_RemainsUsableAfterSourceDocumentIsDisposed()
        {
            IDictionary<string, object?> normalized;
            using (JsonDocument document = JsonDocument.Parse("""
                {"options":{"region":"US","days":[1,2]},"items":["a",{"value":false},null]}
                """))
            {
                Dictionary<string, object?> source = document.RootElement.EnumerateObject()
                    .ToDictionary(property => property.Name, property => (object?)property.Value);
                normalized = JsonUtil.NormalizeArguments(source)!;
            }

            JsonElement options = (JsonElement)normalized["options"]!;
            Assert.AreEqual(JsonValueKind.Object, options.ValueKind);
            Assert.AreEqual("US", options.GetProperty("region").GetString());
            Assert.AreEqual(2, options.GetProperty("days")[1].GetInt32());
            JsonElement items = (JsonElement)normalized["items"]!;
            Assert.AreEqual(JsonValueKind.Array, items.ValueKind);
            Assert.AreEqual("a", items[0].GetString());
            Assert.IsFalse(items[1].GetProperty("value").GetBoolean());
            Assert.AreEqual(JsonValueKind.Null, items[2].ValueKind);
            Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse("""["a",{"value":false},null]"""),
                JsonElement.Parse(JsonUtil.ArgumentsToJson(normalized)).GetProperty("items")));
        }

        [TestMethod]
        public void NormalizeArguments_NullEmptyAndClrValues_ArePreserved()
        {
            Assert.IsNull(JsonUtil.NormalizeArguments(null));
            var sdkCall = global::Google.GenAI.Types.FunctionCall.FromJson("""{"name":"lookup","args":{}}""", null)!;
            Assert.IsEmpty(JsonUtil.NormalizeArguments(sdkCall.Args!)!);
            object opaque = new();
            sdkCall.Args!["opaque"] = opaque;
            sdkCall.Args["count"] = 7m;
            sdkCall.Args["undefined"] = default(JsonElement);

            IDictionary<string, object?> normalized = JsonUtil.NormalizeArguments(sdkCall.Args!)!;

            Assert.AreSame(opaque, normalized["opaque"]);
            Assert.AreEqual(7m, normalized["count"]);
            Assert.IsNull(normalized["undefined"]);
            Assert.IsInstanceOfType<JsonElement>(sdkCall.Args["undefined"]);
        }

        #endregion

        #region ArgumentsToJson Tests

        [TestMethod]
        public void ArgumentsToJson_Null_ReturnsEmptyObject()
        {
            // Act
            string result = JsonUtil.ArgumentsToJson(null);

            // Assert
            Assert.AreEqual("{}", result);
        }

        [TestMethod]
        public void ArgumentsToJson_EmptyDictionary_ReturnsEmptyObject()
        {
            // Arrange
            Dictionary<string, object?> arguments = new();

            // Act
            string result = JsonUtil.ArgumentsToJson(arguments);

            // Assert
            Assert.AreEqual("{}", result);
        }

        [TestMethod]
        public void ArgumentsToJson_StringValue_ReturnsValidJson()
        {
            // Arrange
            Dictionary<string, object?> arguments = new Dictionary<string, object?>
            {
                { "name", "John Doe" }
            };

            // Act
            string result = JsonUtil.ArgumentsToJson(arguments);

            // Assert
            Assert.IsTrue(result.Contains("\"name\""));
            Assert.IsTrue(result.Contains("\"John Doe\""));

            // Verify it's valid JSON
            using JsonDocument doc = JsonDocument.Parse(result);
            Assert.AreEqual("John Doe", doc.RootElement.GetProperty("name").GetString());
        }

        [TestMethod]
        public void ArgumentsToJson_NumericValue_ReturnsValidJson()
        {
            // Arrange
            Dictionary<string, object?> arguments = new Dictionary<string, object?>
            {
                { "age", 42 },
                { "price", 19.99 }
            };

            // Act
            string result = JsonUtil.ArgumentsToJson(arguments);

            // Assert
            using JsonDocument doc = JsonDocument.Parse(result);
            Assert.AreEqual(42, doc.RootElement.GetProperty("age").GetInt32());
            Assert.AreEqual(19.99, doc.RootElement.GetProperty("price").GetDouble());
        }

        [TestMethod]
        public void ArgumentsToJson_BooleanValue_ReturnsValidJson()
        {
            // Arrange
            Dictionary<string, object?> arguments = new Dictionary<string, object?>
            {
                { "isActive", true },
                { "isDeleted", false }
            };

            // Act
            string result = JsonUtil.ArgumentsToJson(arguments);

            // Assert
            using JsonDocument doc = JsonDocument.Parse(result);
            Assert.IsTrue(doc.RootElement.GetProperty("isActive").GetBoolean());
            Assert.IsFalse(doc.RootElement.GetProperty("isDeleted").GetBoolean());
        }

        [TestMethod]
        public void ArgumentsToJson_NullValue_ReturnsValidJson()
        {
            // Arrange
            Dictionary<string, object?> arguments = new Dictionary<string, object?>
            {
                { "value", null }
            };

            // Act
            string result = JsonUtil.ArgumentsToJson(arguments);

            // Assert
            using JsonDocument doc = JsonDocument.Parse(result);
            Assert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("value").ValueKind);
        }

        [TestMethod]
        public void ArgumentsToJson_MixedValues_ReturnsValidJson()
        {
            // Arrange
            Dictionary<string, object?> arguments = new Dictionary<string, object?>
            {
                { "name", "Alice" },
                { "age", 30 },
                { "isActive", true },
                { "balance", null }
            };

            // Act
            string result = JsonUtil.ArgumentsToJson(arguments);

            // Assert
            using JsonDocument doc = JsonDocument.Parse(result);
            JsonElement root = doc.RootElement;
            Assert.AreEqual("Alice", root.GetProperty("name").GetString());
            Assert.AreEqual(30, root.GetProperty("age").GetInt32());
            Assert.IsTrue(root.GetProperty("isActive").GetBoolean());
            Assert.AreEqual(JsonValueKind.Null, root.GetProperty("balance").ValueKind);
        }

        #endregion

        #region Round-trip Tests

        [TestMethod]
        public void RoundTrip_SimpleValues_MaintainsData()
        {
            // Arrange
            Dictionary<string, object?> original = new Dictionary<string, object?>
            {
                { "name", "Test" },
                { "count", 5 },
                { "enabled", true },
                { "optional", null }
            };

            // Act
            string json = JsonUtil.ArgumentsToJson(original);
            IDictionary<string, object?>? restored = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(restored);
            Assert.AreEqual(original.Count, restored.Count);
            Assert.AreEqual("Test", restored["name"]);
            Assert.AreEqual(5.0, restored["count"]); // Numbers become doubles
            Assert.AreEqual(true, restored["enabled"]);
            Assert.IsNull(restored["optional"]);
        }

        [TestMethod]
        public void RoundTrip_EmptyDictionary_MaintainsStructure()
        {
            // Arrange
            Dictionary<string, object?> original = new Dictionary<string, object?>();

            // Act
            string json = JsonUtil.ArgumentsToJson(original);
            IDictionary<string, object?>? restored = JsonUtil.ExtractArguments(json);

            // Assert
            Assert.IsNotNull(restored);
            Assert.AreEqual(0, restored.Count);
        }

        #endregion

        #region ToJsonSchemaElement Tests

        [TestMethod]
        public void ToJsonSchemaElement_NullInput_ReturnsEmptyObject()
        {
            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(null);

            // Assert
            Assert.AreEqual(JsonValueKind.Object, result.ValueKind);
            Assert.AreEqual(0, result.EnumerateObject().Count());
        }

        [TestMethod]
        public void ToJsonSchemaElement_EmptyDictionary_ReturnsEmptyObject()
        {
            // Arrange
            Dictionary<string, object?> input = new();

            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(input);

            // Assert
            Assert.AreEqual(JsonValueKind.Object, result.ValueKind);
            Assert.AreEqual(0, result.EnumerateObject().Count());
        }

        [TestMethod]
        public void ToJsonSchemaElement_NullValue_WritesJsonNull()
        {
            // Arrange
            Dictionary<string, object?> input = new()
            {
                { "key", null },
            };

            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(input);

            // Assert
            Assert.AreEqual(JsonValueKind.Object, result.ValueKind);
            Assert.AreEqual(JsonValueKind.Null, result.GetProperty("key").ValueKind);
        }

        [TestMethod]
        public void ToJsonSchemaElement_JsonElementValues_WritesCorrectly()
        {
            // Arrange
            using JsonDocument doc = JsonDocument.Parse("""{"name": "Alice", "age": 30, "tags": [1, 2]}""");
            JsonElement root = doc.RootElement;

            Dictionary<string, object?> input = new()
            {
                { "name", root.GetProperty("name") },
                { "age", root.GetProperty("age") },
                { "tags", root.GetProperty("tags") },
            };

            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(input);

            // Assert
            Assert.AreEqual(JsonValueKind.Object, result.ValueKind);
            Assert.AreEqual("Alice", result.GetProperty("name").GetString());
            Assert.AreEqual(30, result.GetProperty("age").GetInt32());
            Assert.AreEqual(JsonValueKind.Array, result.GetProperty("tags").ValueKind);
            Assert.AreEqual(2, result.GetProperty("tags").GetArrayLength());
        }

        [TestMethod]
        public void ToJsonSchemaElement_UndefinedJsonElement_WritesJsonNull()
        {
            // Arrange — default(JsonElement) has ValueKind == Undefined
            Dictionary<string, object?> input = new()
            {
                { "undef", default(JsonElement) },
            };

            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(input);

            // Assert
            Assert.AreEqual(JsonValueKind.Null, result.GetProperty("undef").ValueKind);
        }

        [TestMethod]
        public void ToJsonSchemaElement_JsonDocumentValue_WritesCorrectly()
        {
            // Arrange
            using JsonDocument doc = JsonDocument.Parse("""{"nested": true}""");
            Dictionary<string, object?> input = new()
            {
                { "doc", doc },
            };

            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(input);

            // Assert
            Assert.AreEqual(JsonValueKind.Object, result.GetProperty("doc").ValueKind);
            Assert.IsTrue(result.GetProperty("doc").GetProperty("nested").GetBoolean());
        }

        [TestMethod]
        public void ToJsonSchemaElement_PrimitiveValues_SerializesCorrectly()
        {
            // Arrange
            Dictionary<string, object?> input = new()
            {
                { "text", "hello" },
                { "number", 42 },
                { "flag", true },
                { "pi", 3.14 },
            };

            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(input);

            // Assert
            Assert.AreEqual(JsonValueKind.Object, result.ValueKind);
            Assert.AreEqual("hello", result.GetProperty("text").GetString());
            Assert.AreEqual(42, result.GetProperty("number").GetInt32());
            Assert.IsTrue(result.GetProperty("flag").GetBoolean());
            Assert.AreEqual(3.14, result.GetProperty("pi").GetDouble());
        }

        [TestMethod]
        public void ToJsonSchemaElement_MixedValues_ProducesCorrectObject()
        {
            // Arrange
            using JsonDocument doc = JsonDocument.Parse("""[1, 2, 3]""");
            Dictionary<string, object?> input = new()
            {
                { "name", "Bob" },
                { "count", 7 },
                { "active", false },
                { "missing", null },
                { "items", doc.RootElement },
            };

            // Act
            JsonElement result = JsonUtil.ToJsonSchemaElement(input);

            // Assert
            Assert.AreEqual(JsonValueKind.Object, result.ValueKind);
            Assert.AreEqual(5, result.EnumerateObject().Count());
            Assert.AreEqual("Bob", result.GetProperty("name").GetString());
            Assert.AreEqual(7, result.GetProperty("count").GetInt32());
            Assert.IsFalse(result.GetProperty("active").GetBoolean());
            Assert.AreEqual(JsonValueKind.Null, result.GetProperty("missing").ValueKind);
            Assert.AreEqual(JsonValueKind.Array, result.GetProperty("items").ValueKind);
            Assert.AreEqual(3, result.GetProperty("items").GetArrayLength());
        }

        #endregion

        #region ToJsonSchemaDictionary Tests

        [TestMethod]
        public void ToJsonSchemaDictionary_NullInput_ReturnsEmptyDictionary()
        {
            // Act
            IReadOnlyDictionary<string, JsonElement> result = JsonUtil.ToJsonSchemaDictionary(null);

            // Assert
            Assert.AreEqual(0, result.Count);
        }

        [TestMethod]
        public void ToJsonSchemaDictionary_EmptyDictionary_ReturnsEmptyDictionary()
        {
            // Arrange
            Dictionary<string, object?> input = new();

            // Act
            IReadOnlyDictionary<string, JsonElement> result = JsonUtil.ToJsonSchemaDictionary(input);

            // Assert
            Assert.AreEqual(0, result.Count);
        }

        [TestMethod]
        public void ToJsonSchemaDictionary_JsonElementValues_ReturnsClonesCorrectly()
        {
            // Arrange
            using JsonDocument doc = JsonDocument.Parse("""{"name": "Alice", "age": 30, "tags": [1, 2]}""");
            JsonElement root = doc.RootElement;

            Dictionary<string, object?> input = new()
            {
                { "name", root.GetProperty("name") },
                { "age", root.GetProperty("age") },
                { "tags", root.GetProperty("tags") },
            };

            // Act
            IReadOnlyDictionary<string, JsonElement> result = JsonUtil.ToJsonSchemaDictionary(input);
            doc.Dispose();

            // Assert
            Assert.AreEqual(3, result.Count);
            Assert.AreEqual(JsonValueKind.String, result["name"].ValueKind);
            Assert.AreEqual("Alice", result["name"].GetString());
            Assert.AreEqual(JsonValueKind.Number, result["age"].ValueKind);
            Assert.AreEqual(30, result["age"].GetInt32());
            Assert.AreEqual(JsonValueKind.Array, result["tags"].ValueKind);
            CollectionAssert.AreEqual(new[] { 1, 2 },
                result["tags"].EnumerateArray().Select(tag => tag.GetInt32()).ToArray());
        }

        [TestMethod]
        public void ToJsonSchemaDictionary_NullValue_ProducesJsonNull()
        {
            // Arrange
            Dictionary<string, object?> input = new()
            {
                { "key", null },
            };

            // Act
            IReadOnlyDictionary<string, JsonElement> result = JsonUtil.ToJsonSchemaDictionary(input);

            // Assert
            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(JsonValueKind.Null, result["key"].ValueKind);
        }

        [TestMethod]
        public void ToJsonSchemaDictionary_PrimitiveValues_SerializesCorrectly()
        {
            // Arrange
            Dictionary<string, object?> input = new()
            {
                { "text", "hello" },
                { "number", 42 },
                { "flag", true },
                { "pi", 3.14 },
            };

            // Act
            IReadOnlyDictionary<string, JsonElement> result = JsonUtil.ToJsonSchemaDictionary(input);

            // Assert
            Assert.AreEqual(4, result.Count);
            Assert.AreEqual("hello", result["text"].GetString());
            Assert.AreEqual(42, result["number"].GetInt32());
            Assert.IsTrue(result["flag"].GetBoolean());
            Assert.AreEqual(3.14, result["pi"].GetDouble());
        }

        [TestMethod]
        public void ToJsonSchemaDictionary_UndefinedJsonElement_ProducesJsonNull()
        {
            // Arrange — default(JsonElement) has ValueKind == Undefined
            Dictionary<string, object?> input = new()
            {
                { "undef", default(JsonElement) },
            };

            // Act
            IReadOnlyDictionary<string, JsonElement> result = JsonUtil.ToJsonSchemaDictionary(input);

            // Assert
            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(JsonValueKind.Null, result["undef"].ValueKind);
        }

        [TestMethod]
        public void ToJsonSchemaDictionary_JsonDocumentValue_ReturnsClonesCorrectly()
        {
            // Arrange
            JsonDocument doc = JsonDocument.Parse("""{"nested": true}""");
            Dictionary<string, object?> input = new()
            {
                { "doc", doc },
            };

            // Act
            IReadOnlyDictionary<string, JsonElement> result = JsonUtil.ToJsonSchemaDictionary(input);

            // Assert
            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(JsonValueKind.Object, result["doc"].ValueKind);
            Assert.IsTrue(result["doc"].GetProperty("nested").GetBoolean());

            // Dispose after to verify the clone is independent
            doc.Dispose();
            Assert.AreEqual(JsonValueKind.Object, result["doc"].ValueKind);
        }

        #endregion

        #region IsValidAgainstSchema Tests

        [TestMethod]
        public void IsValidAgainstSchema_ConformingJson_ReturnsTrue()
        {
            // Arrange
            using JsonDocument schemaDoc = JsonDocument.Parse(
                """
                {
                    "type": "object",
                    "properties": {
                        "animal": { "type": "string" },
                        "legs": { "type": "integer" }
                    },
                    "required": [ "animal", "legs" ],
                    "additionalProperties": false
                }
                """);
            using JsonDocument jsonDoc = JsonDocument.Parse("""{"animal":"spider","legs":8}""");

            // Act
            bool result = JsonUtil.IsValidAgainstSchema(schemaDoc.RootElement, jsonDoc.RootElement);

            // Assert
            Assert.IsTrue(result);
        }

        [TestMethod]
        [DataRow("{\"animal\":\"spider\",\"legs\":\"eight\"}")]
        [DataRow("{\"animal\":\"spider\",\"legs\":8,\"extra\":true}")]
        [DataRow("{\"animal\":\"spider\"}")]
        public void IsValidAgainstSchema_NonConformingJson_ReturnsFalse(string invalidJson)
        {
            // Arrange
            using JsonDocument schemaDoc = JsonDocument.Parse(
                """
                {
                    "type": "object",
                    "properties": {
                        "animal": { "type": "string" },
                        "legs": { "type": "integer" }
                    },
                    "required": [ "animal", "legs" ],
                    "additionalProperties": false
                }
                """);
            using JsonDocument jsonDoc = JsonDocument.Parse(invalidJson);

            // Act
            bool result = JsonUtil.IsValidAgainstSchema(schemaDoc.RootElement, jsonDoc.RootElement);

            // Assert
            Assert.IsFalse(result);
        }

        [TestMethod]
        public void IsValidAgainstSchema_ConformingJsonString_ReturnsTrue()
        {
            // Arrange
            using JsonDocument schemaDoc = JsonDocument.Parse(
                """
                {
                    "type": "object",
                    "properties": {
                        "animal": { "type": "string" },
                        "legs": { "type": "integer" }
                    },
                    "required": [ "animal", "legs" ],
                    "additionalProperties": false
                }
                """);
            string json = """{"animal":"spider","legs":8}""";

            // Act
            bool result = JsonUtil.IsValidAgainstSchema(schemaDoc.RootElement, json);

            // Assert
            Assert.IsTrue(result);
        }

        [TestMethod]
        [DataRow("{\"animal\":\"spider\",\"legs\":\"eight\"}")]
        [DataRow("{\"animal\":\"spider\",\"legs\":8,\"extra\":true}")]
        [DataRow("{\"animal\":\"spider\"}")]
        public void IsValidAgainstSchema_NonConformingJsonString_ReturnsFalse(string invalidJson)
        {
            // Arrange
            using JsonDocument schemaDoc = JsonDocument.Parse(
                """
                {
                    "type": "object",
                    "properties": {
                        "animal": { "type": "string" },
                        "legs": { "type": "integer" }
                    },
                    "required": [ "animal", "legs" ],
                    "additionalProperties": false
                }
                """);
            string json = invalidJson;

            // Act
            bool result = JsonUtil.IsValidAgainstSchema(schemaDoc.RootElement, json);

            // Assert
            Assert.IsFalse(result);
        }

        [TestMethod]
        public void IsValidAgainstSchema_InvalidJsonString_ReturnsFalse()
        {
            // Arrange
            using JsonDocument schemaDoc = JsonDocument.Parse(
                """
                {
                    "type": "object",
                    "properties": {
                        "animal": { "type": "string" }
                    },
                    "required": [ "animal" ]
                }
                """);
            string json = "{\"animal\":\"spider\"";

            // Act
            bool result = JsonUtil.IsValidAgainstSchema(schemaDoc.RootElement, json);
            
            // Assert
            Assert.IsFalse(result);
        }

        #endregion
    }
}
