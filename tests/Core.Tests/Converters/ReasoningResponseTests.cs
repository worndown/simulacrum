using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Core.Tests.Utilities;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class ReasoningResponseTests
{
    private const string Completion = """
                                      {"id":"chat1","object":"chat.completion","created":1700000000,"model":"test-model",
                                       "choices":[{"index":0,"message":{"role":"assistant","content":"answer","reasoning_content":"secret"},"finish_reason":"stop"}],
                                       "usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12}}
                                      """;

    [TestMethod]
    [DataRow(ReasoningOutput.None)]
    [DataRow(ReasoningOutput.Summary)]
    [DataRow(ReasoningOutput.Full)]
    public async Task Completions_PreserveReasoningAndReplay(ReasoningOutput output)
    {
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(Completion);
        using HttpClient http = new(handler);
        IModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax, ModelPublishers.DeepSeek);
        using OpenAICompletionsChatClient client = new(Sdk(http).GetChatClient(model.Id), model);
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")],
            new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low, Output = output } });
        Assert.AreEqual("answer", response.Messages[0].Text);
        Assert.AreEqual("secret", response.Messages[0].ReasoningText);
        AssertReplay(response.Messages[0]);
        Assert.HasCount(1, handler.Requests);
        using JsonDocument request = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.AreEqual("low", request.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [TestMethod]
    [DataRow(ReasoningOutput.None)]
    [DataRow(ReasoningOutput.Summary)]
    [DataRow(ReasoningOutput.Full)]
    public async Task StreamingCompletions_PreserveReasoningDeltasAndReplay(ReasoningOutput output)
    {
        const string sse = """
                           data: {"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[{"index":0,"delta":{"role":"assistant","reasoning_content":"sec"},"finish_reason":null}]}

                           data: {"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[{"index":0,"delta":{"reasoning_content":"ret","content":"answer"},"finish_reason":null}]}

                           data: {"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12}}

                           data: [DONE]


                           """;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
        }));
        using HttpClient http = new(handler);
        IModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.OptionalMax, ModelPublishers.DeepSeek);
        using OpenAICompletionsChatClient client = new(Sdk(http).GetChatClient(model.Id), model);
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")],
                           new ChatOptions { Reasoning = new ReasoningOptions { Output = output } }))
        {
            updates.Add(update);
        }

        CollectionAssert.AreEqual(new[] { "sec", "ret" }, updates.SelectMany(update => update.Contents)
            .OfType<TextReasoningContent>().Select(content => content.Text).ToArray());
        ChatResponse response = updates.ToChatResponse();
        Assert.AreEqual("answer", response.Messages[0].Text);
        Assert.AreEqual("secret", response.Messages[0].ReasoningText);
        AssertReplay(response.Messages[0]);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(10L, response.Usage!.InputTokenCount);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(ReasoningOutput.None)]
    [DataRow(ReasoningOutput.Summary)]
    [DataRow(ReasoningOutput.Full)]
    public async Task Responses_PreserveSummaryAndOriginalSignedItem(ReasoningOutput output)
    {
        const string json = """
                            {"id":"resp1","object":"response","created_at":1700000000,"status":"completed","model":"test-model",
                             "output":[{"type":"reasoning","id":"rs1","summary":[{"type":"summary_text","text":"secret"}],"encrypted_content":"encrypted"},
                                       {"type":"message","id":"msg1","role":"assistant","status":"completed","content":[{"type":"output_text","text":"answer","annotations":[]}]}],
                             "usage":{"input_tokens":10,"output_tokens":2,"total_tokens":12,"input_tokens_details":{"cached_tokens":0},"output_tokens_details":{"reasoning_tokens":1}}}
                            """;
        using ScriptedHttpHandler handler = ScriptedHttpHandler.ForJson(json);
        using HttpClient http = new(handler);
        IModelInfo model = ReasoningTestSupport.Model(ReasoningCapabilities.MandatoryMax);
        using OpenAIResponsesChatClient client = new(Sdk(http).GetResponsesClient(), model);
        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "question")],
            new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High, Output = output } });
        Assert.AreEqual("answer", response.Messages[0].Text);
        Assert.AreEqual("secret", response.Messages[0].ReasoningText);
        TextReasoningContent reasoning = response.Messages[0].Contents.OfType<TextReasoningContent>().Single();
        Assert.AreEqual("encrypted", reasoning.ProtectedData);
        Assert.IsNotNull(reasoning.RawRepresentation);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(ReasoningOutput.None)]
    [DataRow(ReasoningOutput.Summary)]
    [DataRow(ReasoningOutput.Full)]
    public async Task StreamingResponses_PreserveSummaryDeltasAndSignedReplay(ReasoningOutput output)
    {
        string sse = string.Concat(new[]
        {
            """{"type":"response.created","sequence_number":0,"response":{"id":"resp1","object":"response","created_at":1700000000,"status":"in_progress","model":"test-model","output":[]}}""",
            """{"type":"response.reasoning_summary_text.delta","sequence_number":1,"item_id":"rs1","output_index":0,"summary_index":0,"delta":"secret"}""",
            """{"type":"response.reasoning_summary_part.done","sequence_number":2,"item_id":"rs1","output_index":0,"summary_index":0,"part":{"type":"summary_text","text":"secret"}}""",
            """{"type":"response.output_item.done","sequence_number":3,"output_index":0,"item":{"type":"reasoning","id":"rs1","summary":[{"type":"summary_text","text":"secret"}],"encrypted_content":"encrypted"}}""",
            """{"type":"response.output_text.delta","sequence_number":4,"item_id":"msg1","output_index":1,"content_index":0,"delta":"answer"}""",
            """{"type":"response.completed","sequence_number":5,"response":{"id":"resp1","object":"response","created_at":1700000000,"status":"completed","model":"test-model","output":[],"usage":{"input_tokens":10,"output_tokens":2,"total_tokens":12,"input_tokens_details":{"cached_tokens":0},"output_tokens_details":{"reasoning_tokens":1}}}}"""
        }.Select(json => $"data: {json}\n\n"));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
        }));
        using HttpClient http = new(handler);
        using OpenAIResponsesChatClient client = new(Sdk(http).GetResponsesClient(), ModelRegistry.OpenAI.Gpt61Sol);
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")],
                           new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High, Output = output } }))
        {
            updates.Add(update);
        }

        ChatResponse response = updates.ToChatResponseWithRawRepresentation();
        Assert.AreEqual("answer", response.Messages[0].Text);
        Assert.AreEqual("secret" + Environment.NewLine, response.Messages[0].ReasoningText);
        TextReasoningContent signed = response.Messages[0].Contents.OfType<TextReasoningContent>()
            .Single(content => content.ProtectedData == "encrypted");
        Assert.AreEqual(string.Empty, signed.Text);
        Assert.AreSame(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>()
            .Single(content => content.RawRepresentation is not null), signed);
        Assert.IsTrue(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>()
            .Any(content => content.ProtectedData == "encrypted" && content.RawRepresentation is not null));
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.AreEqual(10L, response.Usage!.InputTokenCount);
        Assert.HasCount(1, handler.Requests);
        CreateResponseOptions replayOptions = OpenAIResponsesConverter.ToResponseCreationOptions(
            response.Messages.Append(new ChatMessage(ChatRole.User, "follow up")), null, ModelRegistry.OpenAI.Gpt61Sol);
        using JsonDocument replay = JsonDocument.Parse(ModelReaderWriter.Write(replayOptions).ToString());
        JsonElement reasoningItem = replay.RootElement.GetProperty("input").EnumerateArray()
            .Single(item => item.GetProperty("type").GetString() == "reasoning");
        Assert.AreEqual("rs1", reasoningItem.GetProperty("id").GetString());
        Assert.AreEqual("encrypted", reasoningItem.GetProperty("encrypted_content").GetString());
        Assert.AreEqual("secret", reasoningItem.GetProperty("summary")[0].GetProperty("text").GetString());
    }

    private static OpenAIClient Sdk(HttpClient http)
        => new(new ApiKeyCredential("test-key"), new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(http) });

    private static void AssertReplay(ChatMessage message)
    {
        List<OpenAI.Chat.ChatMessage> replay = OpenAICompletionsChatClient.ToOpenAIChatMessages([message], null);
        using JsonDocument serialized = JsonDocument.Parse(ModelReaderWriter.Write(replay.Single()).ToString());
        Assert.AreEqual("secret", serialized.RootElement.GetProperty("reasoning_content").GetString());
    }
}