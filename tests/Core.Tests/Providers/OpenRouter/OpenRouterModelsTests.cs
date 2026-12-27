using System.Text.Json;
using Simulacrum.AI.Providers.OpenRouter;

namespace Simulacrum.AI.Core.Tests.Providers.OpenRouter;

[TestClass]
[TestCategory("Unit")]
public sealed class OpenRouterModelsTests
{
    [TestMethod]
    public void FullFixture_DeserializesIdentityArchitectureAndNullableMetadata()
    {
        OpenRouterModelsResponse response = ReadFixture();
        Assert.HasCount(100, response.Data!);
        Assert.AreEqual(452, response.TotalCount);
        Assert.AreEqual("/api/v1/models?offset=100&limit=100", response.Links!.Next);

        OpenRouterModel first = response.Data![0];
        Assert.AreEqual("particle-ai/particle-1", first.Id);
        Assert.AreEqual("particle-ai/particle-1-20261027", first.CanonicalSlug);
        Assert.AreEqual("Particle AI: Particle-1", first.Name);
        Assert.AreEqual(1793207893L, first.Created);
        Assert.AreEqual(1048576, first.ContextLength);
        Assert.IsNotEmpty(first.Description);
        Assert.IsNull(first.HuggingFaceId);
        Assert.IsNull(first.KnowledgeCutoff);
        Assert.IsNull(first.PerRequestLimits);
        Assert.IsNull(first.SupportedVoices);
        Assert.IsNull(first.ExpirationDate);
        Assert.IsNull(first.AliasTarget);
        Assert.IsNull(first.Benchmarks);
        Assert.AreEqual("text+image->text", first.Architecture!.Modality);
        CollectionAssert.AreEqual(new[] { "text", "image" }, first.Architecture.InputModalities);
        CollectionAssert.AreEqual(new[] { "text" }, first.Architecture.OutputModalities);
        Assert.AreEqual("Other", first.Architecture.Tokenizer);
        Assert.IsNull(first.Architecture.InstructType);
        Assert.AreEqual(1048576, first.TopProvider!.ContextLength);
        Assert.AreEqual(131072, first.TopProvider.MaxCompletionTokens);
        Assert.IsFalse(first.TopProvider.IsModerated);
        CollectionAssert.Contains(first.SupportedParameters, "structured_outputs");
        CollectionAssert.Contains(first.Endpoints, "/api/v1/responses");
        Assert.AreEqual("/api/v1/models/particle-ai/particle-1-20261027/endpoints", first.Links!.Details);
        Assert.AreEqual("RecursiveSI/flint", response.Data.Single(m => m.Id == "recursive/flint-v1.0:free").HuggingFaceId);
        Assert.AreEqual(2, response.Data.Count(m => m.KnowledgeCutoff is not null));
    }

    [TestMethod]
    public void FullFixture_PreservesExactPricesAndOverrideConditions()
    {
        OpenRouterModel[] models = ReadFixture().Data!;
        Assert.AreEqual("0.00000005", models[0].Pricing!.Prompt);
        Assert.AreEqual("0.0000005", models[0].Pricing!.Completion);
        Assert.AreEqual("0.000000003", models[0].Pricing!.InputCacheRead);
        Assert.IsNull(models[0].Pricing!.InputCacheWrite);
        Assert.AreEqual("0", models.Single(m => m.Id == "recursive/flint-v1.0:free").Pricing!.Prompt);

        OpenRouterPricingOverride tokenTier = models.Single(m => m.Id == "openai/gpt-6.1-terra-pro").Pricing!.Overrides![0];
        Assert.AreEqual(272000, tokenTier.MinPromptTokens);
        Assert.AreEqual("0.000002", tokenTier.Prompt);
        Assert.AreEqual("0.0000075", tokenTier.Completion);
        Assert.AreEqual("0.0000001", tokenTier.InputCacheRead);
        Assert.AreEqual("0.0000025", tokenTier.InputCacheWrite);
        Assert.IsNull(tokenTier.UtcStart);

        OpenRouterPricingOverride timeTier = models.Single(m => m.Id == "minimax/minimax-m3.1-flash").Pricing!.Overrides![0];
        Assert.AreEqual(1500, timeTier.UtcStart);
        Assert.AreEqual(100, timeTier.UtcEnd);
        Assert.IsNull(timeTier.MinPromptTokens);
        OpenRouterPricingOverride dayTier = models.Single(m => m.Id == "deepseek/deepseek-v4.1-flash-1017").Pricing!.Overrides![0];
        CollectionAssert.AreEqual(new[] { "saturday", "sunday" }, dayTier.UtcDays);

        OpenRouterPricing multimodal = models.Single(m => m.Id == "google/gemini-4-argon").Pricing!;
        Assert.AreEqual("0.000002", multimodal.Audio);
        Assert.AreEqual("0.000002", multimodal.Image);
        Assert.AreEqual("0.0000001", multimodal.InputAudioCache);
        Assert.AreEqual("0.00001", multimodal.InternalReasoning);
        Assert.AreEqual("0.00003", models.Single(m => m.Id == "google/gemini-nano-banana-2.1").Pricing!.ImageOutput);
        Assert.AreEqual("0.0000002", models.Single(m => m.Id == "anthropic/claude-haiku-5.5").Pricing!.InputCacheWrite1H);
        Assert.AreEqual("0.01", models.Single(m => m.Id == "openai/gpt-6.1-terra-pro").Pricing!.WebSearch);
    }

    [TestMethod]
    public void FullFixture_DeserializesReasoningAliasesBenchmarksAndDefaults()
    {
        OpenRouterModel[] models = ReadFixture().Data!;
        Assert.AreEqual(93, models.Count(m => m.Reasoning is not null));
        Assert.AreEqual(8, models.Count(m => m.AliasTarget is not null));
        Assert.AreEqual(43, models.Count(m => m.Benchmarks is not null));
        OpenRouterReasoning reasoning = models[0].Reasoning!;
        Assert.IsFalse(reasoning.Mandatory);
        Assert.IsTrue(reasoning.DefaultEnabled);
        Assert.AreEqual("high", reasoning.DefaultEffort);
        CollectionAssert.Contains(reasoning.SupportedEfforts!, "none");
        Assert.IsNull(reasoning.SupportsMaxTokens);
        Assert.IsTrue(models.Single(m => m.Id == "qwen/qwen3.8-omni-flash").Reasoning!.SupportsMaxTokens);

        OpenRouterAliasTarget alias = models.Single(m => m.Id == "~unbiased/pareto-latest").AliasTarget!;
        Assert.AreEqual("Pareto 26.10", alias.Name);
        Assert.AreEqual("unbiased/pareto-26.10", alias.Slug);
        OpenRouterBenchmarks benchmarks = models.Single(m => m.Id == "moonshotai/kimi-k3.1-pro").Benchmarks!;
        Assert.AreEqual(46d, benchmarks.ArtificialAnalysis!.IntelligenceIndex);
        Assert.IsNull(benchmarks.ArtificialAnalysis.CodingIndex);
        Assert.IsNull(benchmarks.ArtificialAnalysis.AgenticIndex);
        Assert.HasCount(8, benchmarks.DesignArena!);
        Assert.AreEqual("agents", benchmarks.DesignArena![0].Arena);
        Assert.AreEqual("pdf", benchmarks.DesignArena[0].Category);
        Assert.AreEqual(1197, benchmarks.DesignArena[0].Elo);
        Assert.AreEqual(12, benchmarks.DesignArena[0].Rank);
        Assert.AreEqual(50d, benchmarks.DesignArena[0].WinRate);
        Assert.AreEqual(71.3, benchmarks.DesignArena[1].WinRate);

        OpenRouterDefaultParameters defaults = models.Single(m => m.Id == "xingchen-agi/xing4.0-29b-a4b:free").DefaultParameters!;
        Assert.AreEqual(1d, defaults.Temperature);
        Assert.AreEqual(0.95, defaults.TopP);
        Assert.AreEqual(1.05, defaults.RepetitionPenalty);
        Assert.AreEqual(20, models.Single(m => m.Id == "prism-ml/ternary-bonsai-2-9b").DefaultParameters!.TopK);
        Assert.IsNull(models[0].DefaultParameters!.Temperature);
    }

    [TestMethod]
    public void FullFixture_PreservesEveryObservedJsonValue()
    {
        using JsonDocument original = JsonDocument.Parse(OpenRouterFixture.Read());
        JsonElement serialized = JsonSerializer.SerializeToElement(ReadFixture());
        AssertOriginalValuesRetained(original.RootElement, serialized, "$");
    }

    [TestMethod]
    public void UnknownFieldsAndValues_ArePreservedIncludingFormerlyNullFields()
    {
        const string json = """
                            {
                              "future_response": { "version": 2 },
                              "links": { "future_link": "/new" },
                              "data": [{
                                "id": "future/model", "created": 3000000000,
                                "future_model": [1, null, "value"],
                                "architecture": {
                                  "tokenizer": "FutureTokenizer", "input_modalities": ["hologram"],
                                  "instruct_type": { "template": "future" }, "future_architecture": true
                                },
                                "pricing": { "prompt": "1e-12", "future_price": "0.00000000000001" },
                                "reasoning": { "supported_efforts": ["future_effort"], "future_reasoning": false },
                                "default_parameters": { "presence_penalty": 0.5, "future_parameter": { "enabled": true } },
                                "per_request_limits": { "prompt_tokens": 100 },
                                "supported_voices": ["future_voice"], "expiration_date": "2030-01-01"
                              }]
                            }
                            """;
        OpenRouterModelsResponse response = JsonSerializer.Deserialize<OpenRouterModelsResponse>(json)!;
        OpenRouterModel model = response.Data![0];
        Assert.AreEqual(2, response.AdditionalProperties!["future_response"].GetProperty("version").GetInt32());
        Assert.AreEqual("/new", response.Links!.AdditionalProperties!["future_link"].GetString());
        Assert.AreEqual(3000000000L, model.Created);
        Assert.HasCount(3, model.AdditionalProperties!["future_model"].EnumerateArray().ToArray());
        Assert.AreEqual("FutureTokenizer", model.Architecture!.Tokenizer);
        Assert.AreEqual("hologram", model.Architecture.InputModalities![0]);
        Assert.IsTrue(model.Architecture.AdditionalProperties!["future_architecture"].GetBoolean());
        Assert.AreEqual("future", model.Architecture.InstructType!.Value.GetProperty("template").GetString());
        Assert.AreEqual("1e-12", model.Pricing!.Prompt);
        Assert.AreEqual("0.00000000000001", model.Pricing.AdditionalProperties!["future_price"].GetString());
        Assert.AreEqual("future_effort", model.Reasoning!.SupportedEfforts![0]);
        Assert.AreEqual(0.5, model.DefaultParameters!.PresencePenalty);
        Assert.AreEqual(100, model.PerRequestLimits!.Value.GetProperty("prompt_tokens").GetInt32());
        Assert.AreEqual("future_voice", model.SupportedVoices!.Value[0].GetString());
        Assert.AreEqual("2030-01-01", model.ExpirationDate!.Value.GetString());
        using JsonDocument original = JsonDocument.Parse(json);
        AssertOriginalValuesRetained(original.RootElement, JsonSerializer.SerializeToElement(response), "$");
    }

    private static OpenRouterModelsResponse ReadFixture()
        => JsonSerializer.Deserialize<OpenRouterModelsResponse>(OpenRouterFixture.Read())!;

    // Serialization may add absent optional fields, but every original value must survive.
    private static void AssertOriginalValuesRetained(JsonElement original, JsonElement actual, string path)
    {
        Assert.AreEqual(original.ValueKind, actual.ValueKind, path);
        switch (original.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in original.EnumerateObject())
                {
                    Assert.IsTrue(actual.TryGetProperty(property.Name, out JsonElement value), path + "." + property.Name);
                    AssertOriginalValuesRetained(property.Value, value, path + "." + property.Name);
                }

                break;
            case JsonValueKind.Array:
                Assert.AreEqual(original.GetArrayLength(), actual.GetArrayLength(), path);
                for (int i = 0; i < original.GetArrayLength(); i++)
                {
                    AssertOriginalValuesRetained(original[i], actual[i], $"{path}[{i}]");
                }

                break;
            case JsonValueKind.Number:
                Assert.AreEqual(original.GetDouble(), actual.GetDouble(), path);
                break;
            case JsonValueKind.String:
                Assert.AreEqual(original.GetString(), actual.GetString(), path);
                break;
        }
    }
}