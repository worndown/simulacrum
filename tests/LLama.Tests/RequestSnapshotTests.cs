using System.Text;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RequestSnapshotTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Messages_AreEnumeratedOnceBeforeGeneration(bool streaming)
    {
        int enumerations = 0;

        IEnumerable<ChatMessage> Messages()
        {
            if (++enumerations != 1)
            {
                throw new InvalidOperationException("Second enumeration.");
            }

            yield return new ChatMessage(ChatRole.User, [new TextContent("first"), new DataContent(Encoding.UTF8.GetBytes("data"), "text/plain") { Name = "once.txt" }, new TextContent("last")]);
        }

        ScriptedBackend backend = new() { OnPrepare = () => Assert.AreEqual(1, enumerations) };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await TextAttachmentTests.Respond(client, streaming, Messages());
        Assert.AreEqual(1, enumerations);
        StringAssert.Contains(backend.FormattedHistory!.Messages[0].Content, "once.txt");
        Assert.HasCount(3, backend.PreparedRequest!.Messages[0].Parts);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QueuedRequests_SnapshotBuffersContentFramingAndSampling(bool streaming)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        ScriptedBackend firstBackend = new()
        {
            OnDecode = () =>
            {
                entered.TrySetResult();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            }
        };
        ScriptedBackend secondBackend = new() { Tokens = [new ScriptedToken("answer <E"), new ScriptedToken("ND>discarded")] };
        ChatOptions? received = null;
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, options =>
        {
            if (Interlocked.Increment(ref created) == 1)
            {
                return firstBackend;
            }

            Assert.IsTrue(firstBackend.Disposed);
            received = options;
            return secondBackend;
        });
        Task<ChatResponse> first = client.GetResponseAsync([new ChatMessage(ChatRole.User, "first")]);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        byte[] bytes = Encoding.UTF8.GetBytes("original data");
        DataContent attachment = new(bytes, "text/plain") { Name = "original.txt", AdditionalProperties = new AdditionalPropertiesDictionary { ["caller"] = "original" } };
        TextContent text = new("original text");
        TextReasoningContent reasoning = new("original reasoning");
        ChatMessage assistant = new(ChatRole.Assistant, [reasoning, new TextContent("answer")])
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { [LLamaConverter.RawResponseProperty] = "<think>original reasoning</think>answer" }
        };
        ChatMessage user = new(ChatRole.User, [text, attachment]);
        List<ChatMessage> messages = [assistant, user];
        ChatOptions options = new()
        {
            ModelId = "test-model", Instructions = "original instructions", StopSequences = ["<END>"],
            MaxOutputTokens = 2, Temperature = 0.3f, TopP = 0.8f, TopK = 17,
            FrequencyPenalty = -0.2f, PresencePenalty = 0.4f, Seed = 1234,
            ToolMode = ChatToolMode.None, ResponseFormat = ChatResponseFormat.Text
        };
        Task<ChatResponse> second = TextAttachmentTests.Respond(client, streaming, messages, options);
        try
        {
            Assert.AreEqual(1, created);
            Array.Fill(bytes, (byte)'x');
            attachment.Name = "modified.txt";
            attachment.AdditionalProperties!["caller"] = "modified";
            text.Text = "modified text";
            reasoning.Text = "modified reasoning";
            assistant.AdditionalProperties![LLamaConverter.RawResponseProperty] = "modified framing";
            assistant.Role = ChatRole.Tool;
            user.Contents.Clear();
            messages.Clear();
            options.ModelId = "other model";
            options.Instructions = "modified instructions";
            options.StopSequences![0] = "other stop";
            options.MaxOutputTokens = 0;
            options.Temperature = 1.2f;
            options.TopP = 0.1f;
            options.TopK = 2;
            options.FrequencyPenalty = 0.5f;
            options.PresencePenalty = -0.5f;
            options.Seed = 42;
        }
        finally
        {
            release.Set();
        }

        await first;
        ChatResponse response = await second;
        Assert.AreEqual("answer ", response.Text);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(2L, response.Usage!.OutputTokenCount);
        Assert.AreEqual("original instructions", secondBackend.FormattedHistory!.Messages[0].Content);
        Assert.AreEqual("<think>original reasoning</think>answer", secondBackend.FormattedHistory.Messages[1].Content);
        StringAssert.Contains(secondBackend.FormattedHistory.Messages[2].Content, "original text");
        StringAssert.Contains(secondBackend.FormattedHistory.Messages[2].Content, "original.txt");
        StringAssert.Contains(secondBackend.FormattedHistory.Messages[2].Content, "original data");
        Assert.AreEqual("original reasoning", ((LLamaReasoningPart)secondBackend.PreparedRequest!.Messages[0].Parts[0]).Text);
        Assert.AreEqual("test-model", received!.ModelId);
        Assert.AreEqual("original instructions", received.Instructions);
        Assert.AreEqual("<END>", received.StopSequences![0]);
        Assert.AreEqual(2, received.MaxOutputTokens);
        Assert.AreEqual(0.3f, received.Temperature);
        Assert.AreEqual(0.8f, received.TopP);
        Assert.AreEqual(17, received.TopK);
        Assert.AreEqual(-0.2f, received.FrequencyPenalty);
        Assert.AreEqual(0.4f, received.PresencePenalty);
        Assert.AreEqual(1234L, received.Seed);
    }

    [TestMethod]
    public async Task Stream_SnapshotsAtCreationBeforeEnumeration()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("original");
        DataContent data = new(bytes, "text/plain") { Name = "original.txt" };
        List<ChatMessage> messages = [new(ChatRole.User, [data])];
        ChatOptions options = new() { Instructions = "original instructions", MaxOutputTokens = 1 };
        ScriptedBackend backend = new() { Tokens = [new ScriptedToken("answer")] };
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            created++;
            return backend;
        });
        IAsyncEnumerable<ChatResponseUpdate> stream = client.GetStreamingResponseAsync(messages, options);
        Array.Fill(bytes, (byte)'x');
        data.Name = "modified.txt";
        messages.Clear();
        options.Instructions = "modified instructions";
        options.MaxOutputTokens = 0;
        Assert.AreEqual(0, created);
        await foreach (ChatResponseUpdate _ in stream)
        {
        }

        Assert.AreEqual(1, created);
        Assert.AreEqual("original instructions", backend.FormattedHistory!.Messages[0].Content);
        StringAssert.Contains(backend.FormattedHistory.Messages[1].Content, "original.txt");
        StringAssert.Contains(backend.FormattedHistory.Messages[1].Content, "\noriginal\n");
        Assert.AreEqual(1, backend.Samples);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BackendOptionMutations_DoNotChangeRequest(bool streaming)
    {
        ChatOptions options = new() { Instructions = "instructions", MaxOutputTokens = 2, StopSequences = ["<END>"] };
        ScriptedBackend backend = new() { Tokens = [new ScriptedToken("answer <E"), new ScriptedToken("ND>discarded")] };
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, copy =>
        {
            copy!.Instructions = "modified instructions";
            copy.MaxOutputTokens = 0;
            copy.StopSequences!.Clear();
            return backend;
        });
        ChatResponse response = await TextAttachmentTests.Respond(client, streaming,
            [new ChatMessage(ChatRole.User, [new DataContent(Encoding.UTF8.GetBytes("data"), "text/plain")])], options);
        Assert.AreEqual("answer ", response.Text);
        Assert.AreEqual(2L, response.Usage!.OutputTokenCount);
        Assert.AreEqual("instructions", backend.FormattedHistory!.Messages[0].Content);
        Assert.AreEqual("instructions", options.Instructions);
        Assert.AreEqual(2, options.MaxOutputTokens);
        CollectionAssert.AreEqual(new[] { "<END>" }, options.StopSequences!.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TextOnlyRawReplay_PreservesPrecedenceForAllRoles(bool streaming)
    {
        ChatMessage[] messages =
        [
            new(ChatRole.System, "shown system") { RawRepresentation = "raw system" },
            new(ChatRole.Assistant, "shown assistant")
            {
                RawRepresentation = "raw assistant",
                AdditionalProperties = new AdditionalPropertiesDictionary { [LLamaConverter.RawResponseProperty] = "saved assistant" }
            },
            new(ChatRole.User, "shown user") { RawRepresentation = "raw user" }
        ];
        ScriptedBackend backend = new();
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ => backend);
        await TextAttachmentTests.Respond(client, streaming, messages);
        CollectionAssert.AreEqual(new[] { "raw system", "raw assistant", "raw user" }, backend.FormattedHistory!.Messages.Select(message => message.Content).ToArray());
        Assert.AreEqual("shown user", messages[2].Text);
    }

    [TestMethod]
    public void RequestCollections_AreReadOnlyAndOptionsCopiesIndependent()
    {
        LLamaRequest request = LLamaRequest.Create(LlamaTestSupport.Model(),
            [new ChatMessage(ChatRole.User, [new TextContent("text"), new DataContent(Encoding.UTF8.GetBytes("data"), "text/plain")])],
            new ChatOptions { StopSequences = ["STOP"], MaxOutputTokens = 2 });
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<LLamaRequestMessage>)request.Messages).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<LLamaRequestPart>)request.Messages[0].Parts).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)request.StopSequences)[0] = "changed");
        ChatOptions copy = request.CreateBackendOptions()!;
        copy.StopSequences![0] = "changed";
        copy.MaxOutputTokens = 0;
        Assert.AreEqual("STOP", request.CreateBackendOptions()!.StopSequences![0]);
        Assert.AreEqual(2, request.MaxOutputTokens);
        Assert.AreEqual("STOP", request.StopSequences[0]);
        Assert.AreEqual("text", ((LLamaTextPart)request.Messages[0].Parts[0]).Text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RawResponses_CannotHideUnsupportedTypedContent(bool streaming)
    {
        int created = 0;
        using LLamaChatClient client = new(LlamaTestSupport.Model(), 4096, _ =>
        {
            created++;
            return new ScriptedBackend();
        });
        ChatMessage assistant = new(ChatRole.Assistant, [new FunctionCallContent("call", "tool", new Dictionary<string, object?>())]) { RawRepresentation = "raw answer" };
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => TextAttachmentTests.Respond(client, streaming, [assistant, new ChatMessage(ChatRole.User, "question")]));
        Assert.AreEqual(0, created);
        Assert.HasCount(1, assistant.Contents);
    }
}