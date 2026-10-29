using System.Text;
using LLama;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Providers;

namespace Llama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class NativeToolGrammarTests
{
    [TestMethod]
    public void GrammarSamplerEnforcesEnvelopeNamesAndArgumentShapes()
    {
        using LLamaWeights weights = Util.LoadVocabulary("Llama-3.2-3B-Instruct-bf16");
        Verify(GenericFunctionTests.EmptySchema, "{}", true);
        Verify(GenericFunctionTests.EmptySchema, "{\"extra\":1}", false);
        Verify(GenericFunctionTests.CitySchema, "{\"city\":\"Seattle\"}", true);
        Verify(GenericFunctionTests.CitySchema, "{}", false);
        Verify(GenericFunctionTests.CitySchema, "{\"city\":1}", false);
        Verify(FunctionSchemaTests.NestedSchema, "{\"settings\":{\"enabled\":true,\"values\":[1,null,-3]},\"color\":null}", true);
        Verify(FunctionSchemaTests.NestedSchema, "{\"settings\":{\"enabled\":true,\"values\":[1.2]},\"color\":\"red\"}", false);
        Verify(FunctionSchemaTests.RefSchema, "{\"city\":\"Seattle\"}", true);
        Verify(FunctionSchemaTests.RefSchema, "{\"city\":\"London\"}", false);
        Verify(FunctionSchemaTests.RecursiveSchema, "{\"node\":{\"value\":1,\"next\":{\"value\":2,\"next\":null}}}", true);
        Verify("false", "{}", false);
        Verify("{\"properties\":{},\"additionalProperties\":false}", "{}", true);
        Verify("{\"properties\":{},\"additionalProperties\":false}", "{\"extra\":1}", false);
        Verify("{\"type\":\"object\",\"properties\":{\"items\":{\"type\":\"array\",\"items\":false}},\"required\":[\"items\"]}", "{\"items\":[]}", true);
        Verify("{\"type\":\"object\",\"properties\":{\"items\":{\"type\":\"array\",\"items\":false}},\"required\":[\"items\"]}", "{\"items\":[1]}", false);
        const string optional = "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\"},\"b\":{\"type\":\"boolean\"}},\"additionalProperties\":false}";
        Verify(optional, "{}", true);
        Verify(optional, "{\"a\":1}", true);
        Verify(optional, "{\"b\":true}", true);
        Verify(optional, "{\"a\":1,\"b\":false}", true);
        ChatOptions options = new() { Tools = [GenericFunctionTests.Function()], ToolMode = ChatToolMode.RequireSpecific("weather"), AllowMultipleToolCalls = false };
        string grammar = GenericFunctionTests.Request(options).Tools!.Grammar;
        Assert.IsFalse(Accepts(weights, grammar, """{"kind":"answer","text":"hi"}"""));
        Assert.IsFalse(Accepts(weights, grammar, GenericFunctionTests.Envelope("{\"city\":\"Seattle\"}", "ghost")));
        Assert.IsFalse(Accepts(weights, grammar, """{"kind":"tool_calls","calls":[{"name":"weather","arguments":{"city":"Seattle"}},{"name":"weather","arguments":{"city":"Paris"}}]}"""));

        void Verify(string schema, string arguments, bool expected)
        {
            string generated = GenericFunctionTests.Envelope(arguments);
            string compiled = GenericFunctionTests.Request(new() { Tools = [GenericFunctionTests.Function(schema)] }).Tools!.Grammar;
            Assert.AreEqual(expected, Accepts(weights, compiled, generated), generated);
        }
    }

    private static bool Accepts(LLamaWeights weights, string grammar, string text)
    {
        using SafeLLamaSamplerChainHandle sampler = SafeLLamaSamplerChainHandle.Create(LLamaSamplerChainParams.Default());
        sampler.AddGrammar(weights.NativeHandle, grammar, "root");
        foreach (LLamaToken token in weights.NativeHandle.Tokenize(text, false, false, Encoding.UTF8).Append(weights.Vocab.EOS!.Value))
        {
            LLamaTokenData[] data = [new(token, 0, 0)];
            using (LLamaTokenDataArrayNative.Create(new LLamaTokenDataArray(data), out LLamaTokenDataArrayNative candidates))
                sampler.Apply(ref candidates);
            if (float.IsNegativeInfinity(data[0].Logit)) return false;
            sampler.Accept(token);
        }
        return true;
    }
}
