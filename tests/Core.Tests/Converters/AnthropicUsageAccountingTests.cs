using System.Reflection;
using System.Text.Json;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class AnthropicUsageAccountingTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CanonicalUsage_NormalizesCacheAndReasoningAcrossResponsePaths(bool streaming)
    {
        UsageDetails usage = await ResponseUsageAsync(streaming, CanonicalUsage, CanonicalUsage);
        AssertUsage(usage, 35, 99, 7, 3, 11);
    }

    [TestMethod]
    public void DeltaUsageConverter_NormalizesNativeCounters()
    {
        MessageDeltaUsage native = JsonSerializer.Deserialize<MessageDeltaUsage>(CanonicalUsage)!;
        AssertUsage(AnthropicConverter.ToUsageDetails(native), 35, 99, 7, 3, 11);
    }

    [TestMethod]
    public async Task OutputOnlyDeltas_PreserveStartInputCacheAndReasoning()
    {
        UsageDetails usage = await StreamingUsageAsync(CanonicalStartUsage,
            """{"output_tokens":50}""", """{"output_tokens":99}""");
        AssertUsage(usage, 35, 99, 7, 3, 11);
    }

    [TestMethod]
    public async Task CumulativeDeltas_ReplaceAllCountersIncludingRepeatedSnapshots()
    {
        const string intermediate = """
                                    {"input_tokens":20,"cache_creation_input_tokens":5,"cache_read_input_tokens":2,
                                     "output_tokens":50,"output_tokens_details":{"thinking_tokens":9}}
                                    """;
        UsageDetails usage = await StreamingUsageAsync(
            """{"input_tokens":10,"cache_creation_input_tokens":1,"cache_read_input_tokens":1,"output_tokens":4,"output_tokens_details":{"thinking_tokens":2}}""",
            intermediate, intermediate, CanonicalUsage, CanonicalUsage);
        AssertUsage(usage, 35, 99, 7, 3, 11);
    }

    [TestMethod]
    [DataRow("input_tokens", 40)]
    [DataRow("cache_creation_input_tokens", 33)]
    [DataRow("cache_read_input_tokens", 39)]
    public async Task PartialInputDelta_PreservesOtherComponents(string component, int expectedInput)
    {
        int value = component == "input_tokens" ? 30 : component == "cache_creation_input_tokens" ? 5 : 7;
        UsageDetails usage = await StreamingUsageAsync(CanonicalStartUsage,
            $$"""{"{{component}}":{{value}},"output_tokens":99}""");
        AssertUsage(usage, expectedInput, 99,
            component == "cache_creation_input_tokens" ? 5 : 7,
            component == "cache_read_input_tokens" ? 7 : 3, 11);
    }

    [TestMethod]
    [DataRow("\"input_tokens\":null,\"cache_creation_input_tokens\":null,\"cache_read_input_tokens\":null,\"output_tokens_details\":null,")]
    [DataRow("")]
    public async Task OptionalDeltaValues_NullOrOmittedPreservePreviousCounters(string optionalFields)
    {
        UsageDetails usage = await StreamingUsageAsync(CanonicalStartUsage,
            $$"""{ {{optionalFields}} "output_tokens":50 }""",
            """{"output_tokens":99}""");
        AssertUsage(usage, 35, 99, 7, 3, 11);
    }

    [TestMethod]
    [DataRow("input_tokens", 10, 99, 7, 3, 11)]
    [DataRow("cache_creation_input_tokens", 28, 99, 0, 3, 11)]
    [DataRow("cache_read_input_tokens", 32, 99, 7, 0, 11)]
    [DataRow("output_tokens", 35, 0, 7, 3, 11)]
    [DataRow("thinking_tokens", 35, 99, 7, 3, 0)]
    public async Task ExplicitZero_ReplacesPreviouslyReportedCounter(
        string counter, int input, int output, int creation, int read, int reasoning)
    {
        string delta = counter switch
        {
            "output_tokens" => """{"output_tokens":0}""",
            "thinking_tokens" => """{"output_tokens":99,"output_tokens_details":{"thinking_tokens":0}}""",
            _ => $$"""{"{{counter}}":0,"output_tokens":99}"""
        };
        UsageDetails usage = await StreamingUsageAsync(CanonicalStartUsage, delta);
        AssertUsage(usage, input, output, creation, read, reasoning);
    }

    [TestMethod]
    [DataRow(false, "\"cache_creation_input_tokens\":7,", 32, 7, null)]
    [DataRow(true, "\"cache_creation_input_tokens\":7,", 32, 7, null)]
    [DataRow(false, "\"cache_read_input_tokens\":3,", 28, null, 3)]
    [DataRow(true, "\"cache_read_input_tokens\":3,", 28, null, 3)]
    [DataRow(false, "\"cache_creation_input_tokens\":7,\"cache_read_input_tokens\":3,", 35, 7, 3)]
    [DataRow(true, "\"cache_creation_input_tokens\":7,\"cache_read_input_tokens\":3,", 35, 7, 3)]
    [DataRow(false, "", 25, null, null)]
    [DataRow(true, "", 25, null, null)]
    [DataRow(false, "\"cache_creation_input_tokens\":null,\"cache_read_input_tokens\":null,\"output_tokens_details\":null,", 25, null, null)]
    [DataRow(true, "\"cache_creation_input_tokens\":null,\"cache_read_input_tokens\":null,\"output_tokens_details\":null,", 25, null, null)]
    public async Task CacheCombinations_AbsentOptionalCountsRemainNull(
        bool streaming, string optionalFields, int input, int? creation, int? read)
    {
        string nativeUsage = $$"""{ {{optionalFields}} "input_tokens":25,"output_tokens":99 }""";
        UsageDetails usage = await ResponseUsageAsync(streaming, nativeUsage, """{"output_tokens":99}""");
        AssertUsage(usage, input, 99, creation, read, null);
    }

    [TestMethod]
    public async Task StreamWithoutUsageDelta_EmitsStartUsageAtStop()
    {
        UsageDetails usage = await StreamingUsageAsync(CanonicalUsage);
        AssertUsage(usage, 35, 99, 7, 3, 11);
    }

    [TestMethod]
    public async Task StreamingEnumerations_KeepUsageStateLocal()
    {
        Queue<string> streams = new([
            MessageStream(CanonicalStartUsage, """{"output_tokens":99}"""),
            MessageStream("""{"input_tokens":2,"output_tokens":0}""", """{"output_tokens":4}""")
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        AssertUsage(await CollectStreamingUsageAsync(client), 35, 99, 7, 3, 11);
        AssertUsage(await CollectStreamingUsageAsync(client), 2, 4, null, null, null);
        Assert.HasCount(2, handler.Requests);
    }

    private static async Task<UsageDetails> ResponseUsageAsync(bool streaming, string usage, params string[] deltas)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(MessageStream(usage, deltas))
            : ScriptedHttpHandler.JsonResponse(MessageResponse(usage))));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        UsageDetails result = streaming
            ? await CollectStreamingUsageAsync(client)
            : (await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget())).Usage!;
        Assert.HasCount(1, handler.Requests);
        Assert.AreEqual(new Uri(Endpoint + "v1/messages"), handler.Requests[0].Uri);
        return result;
    }

    private static Task<UsageDetails> StreamingUsageAsync(string startUsage, params string[] deltas)
        => ResponseUsageAsync(true, startUsage, deltas);

    private static async Task<UsageDetails> CollectStreamingUsageAsync(AnthropicMessagesChatClient client)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()))
        {
            updates.Add(update);
        }

        UsageContent[] usageContents = updates.SelectMany(update => update.Contents).OfType<UsageContent>().ToArray();
        Assert.HasCount(1, usageContents);
        Assert.AreSame(usageContents[0], updates[^1].Contents.OfType<UsageContent>().Single());
        UsageDetails terminal = usageContents[0].Details;
        ChatResponse assembled = updates.ToChatResponseWithRawRepresentation();
        Assert.IsNotNull(assembled.Usage);
        Assert.AreEqual("ok", assembled.Text);
        foreach (PropertyInfo property in typeof(UsageDetails).GetProperties().Where(p => p.Name != nameof(UsageDetails.AdditionalCounts)))
        {
            Assert.AreEqual(property.GetValue(terminal), property.GetValue(assembled.Usage), property.Name);
        }

        CollectionAssert.AreEquivalent(
            terminal.AdditionalCounts?.ToArray() ?? [], assembled.Usage.AdditionalCounts?.ToArray() ?? []);
        return terminal;
    }

    private static void AssertUsage(UsageDetails usage, long input, long output, long? creation, long? read, long? reasoning)
    {
        Assert.IsNotNull(usage);
        Assert.AreEqual(input, usage.InputTokenCount, nameof(UsageDetails.InputTokenCount));
        Assert.AreEqual(output, usage.OutputTokenCount, nameof(UsageDetails.OutputTokenCount));
        Assert.AreEqual(input + output, usage.TotalTokenCount, nameof(UsageDetails.TotalTokenCount));
        Assert.AreEqual(read, usage.CachedInputTokenCount, nameof(UsageDetails.CachedInputTokenCount));
        Assert.AreEqual(reasoning, usage.ReasoningTokenCount, nameof(UsageDetails.ReasoningTokenCount));
        Dictionary<string, long> expected = [];
        if (creation is { } creationCount)
        {
            expected[nameof(Usage.CacheCreationInputTokens)] = creationCount;
        }

        if (read is { } readCount)
        {
            expected[nameof(Usage.CacheReadInputTokens)] = readCount;
        }

        CollectionAssert.AreEquivalent(expected.ToArray(), usage.AdditionalCounts?.ToArray() ?? []);
    }
}