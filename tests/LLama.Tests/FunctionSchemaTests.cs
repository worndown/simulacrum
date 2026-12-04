using System.Text.Json;
using Json.Schema;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class FunctionSchemaTests
{
    internal const string NestedSchema = """{"type":"object","properties":{"settings":{"type":"object","properties":{"enabled":{"type":"boolean"},"values":{"type":"array","items":{"type":["integer","null"]}}},"required":["enabled","values"],"additionalProperties":false},"color":{"enum":["red","blue",null]}},"required":["settings","color"],"additionalProperties":false}""";
    internal const string RefSchema = """{"type":"object","$defs":{"city":{"type":"string","enum":["Seattle","Paris"]}},"properties":{"city":{"$ref":"#/$defs/city"}},"required":["city"],"additionalProperties":false}""";
    internal const string RecursiveSchema = """{"type":"object","$defs":{"node":{"type":"object","properties":{"value":{"type":"integer"},"next":{"anyOf":[{"type":"null"},{"$ref":"#/$defs/node"}]}},"required":["value","next"],"additionalProperties":false}},"properties":{"node":{"$ref":"#/$defs/node"}},"required":["node"],"additionalProperties":false}""";

    [TestMethod]
    [DataRow(GenericFunctionTests.EmptySchema, "{}", true)]
    [DataRow(GenericFunctionTests.EmptySchema, "{\"extra\":1}", false)]
    [DataRow(NestedSchema, "{\"settings\":{\"enabled\":true,\"values\":[1,null,-3]},\"color\":null}", true)]
    [DataRow(NestedSchema, "{\"settings\":{\"enabled\":false,\"values\":[]},\"color\":\"blue\"}", true)]
    [DataRow(NestedSchema, "{\"settings\":{\"enabled\":true,\"values\":[1.2]},\"color\":\"red\"}", false)]
    [DataRow(NestedSchema, "{\"settings\":{\"enabled\":true,\"values\":[1]},\"color\":\"green\"}", false)]
    [DataRow(NestedSchema, "{\"settings\":{\"enabled\":\"yes\",\"values\":[1]},\"color\":\"red\"}", false)]
    [DataRow(RefSchema, "{\"city\":\"Seattle\"}", true)]
    [DataRow(RefSchema, "{\"city\":\"London\"}", false)]
    [DataRow(RecursiveSchema, "{\"node\":{\"value\":1,\"next\":{\"value\":2,\"next\":null}}}", true)]
    [DataRow(RecursiveSchema, "{\"node\":{\"value\":1,\"next\":{\"value\":\"bad\",\"next\":null}}}", false)]
    [DataRow("{\"type\":\"object\",\"properties\":{\"count\":{\"type\":\"integer\",\"minimum\":2,\"maximum\":4}},\"required\":[\"count\"]}", "{\"count\":1}", false)]
    [DataRow("{\"type\":\"object\",\"properties\":{\"code\":{\"type\":\"string\",\"pattern\":\"^[A-Z]{2}$\"}},\"required\":[\"code\"]}", "{\"code\":\"aa\"}", false)]
    [DataRow("{\"type\":\"object\",\"properties\":{\"values\":{\"type\":\"array\",\"uniqueItems\":true}},\"required\":[\"values\"]}", "{\"values\":[1,1]}", false)]
    [DataRow("{\"type\":\"object\",\"properties\":{\"city\":{\"$ref\":\"#/$defs/text\",\"maxLength\":3}},\"$defs\":{\"text\":{\"type\":\"string\"}}}", "{\"city\":\"Seattle\"}", false)]
    [DataRow("{\"type\":\"object\",\"properties\":{\"choice\":{\"oneOf\":[{\"type\":\"integer\"},{\"type\":\"number\"}]}}}", "{\"choice\":1}", false)]
    [DataRow("{\"allOf\":[{\"type\":\"object\",\"required\":[\"city\"]}]}", "{}", false)]
    [DataRow("{\"type\":\"object\",\"properties\":{\"items\":{\"type\":\"array\",\"prefixItems\":[{\"type\":\"string\"}],\"items\":false}}}", "{\"items\":[\"first\"]}", true)]
    [DataRow("{\"type\":\"object\",\"properties\":{\"items\":{\"type\":\"array\",\"prefixItems\":[{\"type\":\"string\"}],\"items\":false}}}", "{\"items\":[\"first\",1]}", false)]
    [DataRow("{\"type\":\"object\",\"patternProperties\":{\"^value-\":{\"type\":\"integer\"}},\"additionalProperties\":false}", "{\"value-a\":1}", true)]
    [DataRow("{\"type\":\"object\",\"patternProperties\":{\"^value-\":{\"type\":\"integer\"}},\"additionalProperties\":false}", "{\"value-a\":\"wrong\"}", false)]
    public async Task CompleteArguments_AreValidatedAgainstOriginalSchema(string schema, string arguments, bool valid)
    {
        using LLamaChatClient client = new(GenericFunctionTests.Model(), 4096, _ => GenericFunctionTests.Backend(GenericFunctionTests.Envelope(arguments)));
        ChatOptions options = new() { Tools = [GenericFunctionTests.Function(schema)] };
        if (!valid)
        {
            await Assert.ThrowsExactlyAsync<SimulacrumChatException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options));
        }
        else
        {
            ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")], options);
            Assert.HasCount(1, response.Messages[0].Contents.OfType<FunctionCallContent>());
        }
    }

    [TestMethod]
    [DataRow("{\"type\":\"object\",\"properties\":{\"x\":{\"$ref\":\"https://example.com/schema\"}}}", typeof(NotSupportedException), "https://example.com/schema")]
    [DataRow("{\"$ref\":\"file:///private/schema.json\"}", typeof(NotSupportedException), "file:///private/schema.json")]
    [DataRow("{\"$defs\":{\"unused\":{\"$ref\":\"other.json\"}},\"type\":\"object\"}", typeof(NotSupportedException), "other.json")]
    [DataRow("{\"type\":\"object\",\"properties\":{\"x\":{\"$id\":\"nested\",\"type\":\"string\"}}}", typeof(NotSupportedException), "Nested schema $id")]
    [DataRow("{\"$ref\":\"#\"}", typeof(JsonSchemaException), "reference")]
    [DataRow("{\"$ref\":\"#/$defs/absent\"}", typeof(ArgumentException), "Unresolved local schema reference '#/$defs/absent'")]
    public void UnsafeOrUnresolvedSchemaReferences_FailBeforeGeneration(string schema, Type expectedType, string diagnostic)
    {
        Action create = () => GenericFunctionTests.Request(new ChatOptions { Tools = [GenericFunctionTests.Function(schema)] });
        Exception error = expectedType == typeof(ArgumentException)
            ? Assert.ThrowsExactly<ArgumentException>(create)
            : expectedType == typeof(JsonSchemaException)
                ? Assert.ThrowsExactly<JsonSchemaException>(create)
                : Assert.ThrowsExactly<NotSupportedException>(create);
        StringAssert.Contains(error.Message, diagnostic);
    }

    [TestMethod]
    public void Compiler_PreservesConstraintsAndBoundsRuleExpansion()
    {
        LlamaToolProtocol tools = GenericFunctionTests.Request(new ChatOptions { Tools = [GenericFunctionTests.Function("""{"type":"object","properties":{"name":{"type":"string","pattern":"^[A-Z]+$","maxLength":12},"count":{"type":"integer","minimum":1}}}""")] }).Tools!;
        CollectionAssert.AreEquivalent(new[] { "pattern", "maxLength", "minimum" }, tools.ValidationOnlyConstraints.ToArray());
        string schema = JsonSerializer.Serialize(new { type = "object", properties = Enumerable.Range(0, 1500).ToDictionary(i => "p" + i, _ => new { type = "string" }) });
        Assert.ThrowsExactly<ArgumentException>(() => GenericFunctionTests.Request(new ChatOptions { Tools = [GenericFunctionTests.Function(schema)] }));
    }

    [TestMethod]
    public void DeclarationsAndSchemas_AreIsolatedFromMutation()
    {
        using JsonDocument schema = JsonDocument.Parse(GenericFunctionTests.CitySchema);
        MutableDeclaration declaration = new() { FunctionName = "weather", FunctionDescription = "original", Schema = schema.RootElement };
        ChatOptions options = new() { Tools = [declaration], AllowMultipleToolCalls = false, ToolMode = ChatToolMode.RequireSpecific("weather") };
        LlamaRequest request = GenericFunctionTests.Request(options);
        declaration.FunctionName = "changed";
        declaration.FunctionDescription = "changed";
        declaration.Schema = JsonElement.Parse(GenericFunctionTests.EmptySchema);
        options.Tools.Clear();
        options.ToolMode = ChatToolMode.None;
        schema.Dispose();
        Assert.AreEqual("weather", request.Tools!.Functions.Single().Name);
        Assert.AreEqual("original", request.Tools.Functions.Single().Description);
        StringAssert.Contains(request.Tools.Functions.Single().Schema.GetRawText(), "city");
        ChatOptions copy = request.CreateBackendOptions()!;
        copy.Tools!.Clear();
        copy.AdditionalProperties!.Clear();
        Assert.HasCount(1, request.CreateBackendOptions()!.Tools!);
        Assert.IsNotEmpty(request.Tools.Grammar);
        Assert.IsFalse(request.Tools.AllowMultiple);
        Assert.AreEqual("weather", request.Tools.RequiredName);
    }

    private sealed class MutableDeclaration : AIFunctionDeclaration
    {
        internal string FunctionName { get; set; } = "";
        internal string FunctionDescription { get; set; } = "";
        internal JsonElement Schema { get; set; }
        public override string Name => this.FunctionName;
        public override string Description => this.FunctionDescription;
        public override JsonElement JsonSchema => this.Schema;
    }
}