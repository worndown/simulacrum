using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Extensions;
using Simulacrum.AI.Integration.Tests.Tools;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Integration.Tests;

[TestClass]
public class ChatClientStreamingTests : IntegrationTestsBase
{
    /// <summary>
    /// Verifies that a basic ping request succeeds when no chat options are supplied.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini")]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra")]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5")]
    [DataRow(Provider.Google, "gemini-3.8-flash")]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash")]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b")]
    public async Task Ping_NullOptions(Provider provider, string modelId)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Ping], options: null).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.IsTrue(response.Message.Contents.Count(x => x is TextContent) > 0);
        Assert.IsFalse(string.IsNullOrEmpty(response.Text));
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that a prompt succeeds with default chat options for the specified reasoning effort.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task Prompt_OptionsReasoning(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput }
        };

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Message, reasoningEffort);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that prompt instructions are honored for the specified reasoning effort.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task Prompt_OptionsInstructions(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            Instructions = "Always speak like you are a pirate."
        };

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Archimedes], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Message, reasoningEffort);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that a system message in the input history is processed correctly.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task Prompt_OptionsSystemMessage(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput }
        };

        List<ChatMessage> input =
        [
            MessageBuilder.CreateSystemPrompt("Always speak like you are a pirate."),
                TestPrompt.Archimedes
        ];

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Message, reasoningEffort);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that a multi-turn streaming conversation can be continued by replaying prior assistant responses.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task Conversation_MultipleTurns(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions
            {
                Effort = reasoningEffort,
                Output = reasoningOutput
            }
        };

        List<ChatMessage> input = [];
        List<ConversationTurnExpectation> turns =
        [
            new("Explain Newton's first law in one paragraph.", "inertia"),
                new("Give me examples of inertia manifestation in everyday life I can relate to.", "inertia"),
                new("Does inertia relate to gravity?", "inertia"),
                new("What was the very first word in this conversation?", "explain")
        ];

        ChatMessage? previousAssistantMessage = null;
        foreach (ConversationTurnExpectation turn in turns)
        {
            if (previousAssistantMessage is not null)
            {
                input.Add(previousAssistantMessage);
            }

            previousAssistantMessage = await ExecuteConversationTurnAsync(
                client,
                client.ModelInfo!,
                reasoningEffort,
                input,
                options,
                turn).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Verifies that a single tool call with arguments is emitted when appropriate.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task ToolCall_Single_WithArguments(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        IChatClient client = this.CreateChatClient(provider, modelId);
        WebSearchTool webSearchTool = new WebSearchTool();

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput},
            ToolMode = new AutoChatToolMode(),
            Tools = [webSearchTool]
        };

        ChatMessage prompt = MessageBuilder.CreateSystemPrompt("Search the web for the latest iPhone version specs.");
        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [prompt], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        AssertFunctionCall(response.Message, webSearchTool);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that a single tool call without arguments is emitted when appropriate.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task ToolCall_Single_NoArguments(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        IChatClient client = this.CreateChatClient(provider, modelId);
        LocationTool locationTool = new LocationTool();

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            ToolMode = new AutoChatToolMode(),
            Tools = [locationTool]
        };


        ChatMessage prompt = MessageBuilder.CreateSystemPrompt("What are my current location coordinates?");
        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [prompt], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        AssertFunctionCall(response.Message, locationTool);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that multi-turn tool calling preserves the expected execution order and completes successfully.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task ToolCall_MultipleTurns(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        const int maxTurns = 5;
        const string fixedDate = "2026-05-19";
        const string fixedWeather = """{"date":"2026-05-19","temperature_c":16,"condition":"Cloudy"}""";

        bool sawLocationCall = false;
        bool sawDateTimeCall = false;
        bool sawWeatherCall = false;
        LocationTool locationTool = new LocationTool();
        DateTimeTool dateTimeTool = new DateTimeTool();
        WeatherTool weatherTool = new WeatherTool();
        List<string> observedToolSequence = [];
        LocationInfo locationInfo = new LocationInfo
        {
            City = "Issaquah",
            Region = "Washington",
            RegionCode = "WA",
            Country = "United States",
            CountryCode = "US",
            Latitude = 47.5301,
            Longitude = 122.0326
        };

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            ToolMode = new AutoChatToolMode(),
            Tools = [locationTool, dateTimeTool, weatherTool]
        };

        IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("What weather at my current location will look like today?")
        ];

        for (int turn = 1; turn <= maxTurns; turn++)
        {
            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
            AssertUsagePopulated(response.Usage);

            if (response.FinishReason == ChatFinishReason.Stop)
            {
                Assert.IsTrue(
                    sawLocationCall,
                    $"Expected '{locationTool.Name}' to be requested before final response. Sequence: {DescribeToolSequence(observedToolSequence)}");
                Assert.IsTrue(
                    sawDateTimeCall,
                    $"Expected '{dateTimeTool.Name}' to be requested before final response. Sequence: {DescribeToolSequence(observedToolSequence)}");
                Assert.IsTrue(
                    sawWeatherCall,
                    $"Expected '{weatherTool.Name}' to be requested before final response. Sequence: {DescribeToolSequence(observedToolSequence)}");
                AssertMessageContentPresent(client.ModelInfo!, response.Message, reasoningEffort);
                return;
            }

            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);

            List<FunctionCallContent> functionCalls = response.Message.Contents.OfType<FunctionCallContent>().ToList();
            Assert.IsTrue(functionCalls.Count > 0, $"Expected at least one function call on turn {turn}.");
            input.Add(response.Message);

            bool hadLocationBeforeTurn = sawLocationCall;
            bool hadDateTimeBeforeTurn = sawDateTimeCall;
            List<AIContent> contents = [];
            foreach (FunctionCallContent functionCall in functionCalls)
            {
                observedToolSequence.Add(functionCall.Name);

                if (functionCall.Name == dateTimeTool.Name)
                {
                    AssertFunctionCall(functionCall, dateTimeTool);
                    sawDateTimeCall = true;
                    contents.Add(new FunctionResultContent(functionCall.CallId, fixedDate));
                }
                else if (functionCall.Name == locationTool.Name)
                {
                    AssertFunctionCall(functionCall, locationTool);
                    sawLocationCall = true;
                    contents.Add(new FunctionResultContent(functionCall.CallId, JsonSerializer.Serialize(locationInfo)));
                }
                else if (functionCall.Name == weatherTool.Name)
                {
                    AssertFunctionCall(functionCall, weatherTool);
                    Assert.IsTrue(
                        hadLocationBeforeTurn,
                        $"Tool '{weatherTool.Name}' was requested before '{locationTool.Name}' completed in a prior turn. Sequence: {DescribeToolSequence(observedToolSequence)}");
                    Assert.IsTrue(
                        hadDateTimeBeforeTurn,
                        $"Tool '{weatherTool.Name}' was requested before '{dateTimeTool.Name}' completed in a prior turn. Sequence: {DescribeToolSequence(observedToolSequence)}");

                    sawWeatherCall = true;
                    contents.Add(new FunctionResultContent(functionCall.CallId, fixedWeather));
                }
                else
                {
                    Assert.Fail($"Unexpected function call '{functionCall.Name}' on turn {turn}. Sequence: {DescribeToolSequence(observedToolSequence)}");
                }
            }

            Assert.IsTrue(
                contents.Count > 0,
                $"Turn {turn} did not produce any tool results to continue the chain. Sequence: {DescribeToolSequence(observedToolSequence)}");
            input.Add(new ChatMessage(ChatRole.Tool, contents));
        }

        Assert.Fail(
            $"Expected all tool calls and a final '{ChatFinishReason.Stop}' response within {maxTurns} turns. " +
            $"Observed location={sawLocationCall}, datetime={sawDateTimeCall}, weather={sawWeatherCall}. " +
            $"Sequence: {DescribeToolSequence(observedToolSequence)}");
    }

    /// <summary>
    /// Verifies that multiple tool calls can be emitted within a single assistant turn.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task ToolCall_MultipleCalls_SameAssistantTurn(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        LocationTool locationTool = new LocationTool();
        DateTimeTool dateTimeTool = new DateTimeTool();
        WeatherTool weatherTool = new WeatherTool();

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            ToolMode = new AutoChatToolMode(),
            Tools = [locationTool, dateTimeTool, weatherTool]
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            MessageBuilder.CreateSystemPrompt("What weather at my current location will look like today?")
        ];

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);

        List<FunctionCallContent> functionCalls = response.Message.Contents.OfType<FunctionCallContent>().ToList();
        Assert.IsTrue(functionCalls.Count >= 2, "Expected at least location and datetime tool calls in the same assistant turn.");

        FunctionCallContent? locationCall = functionCalls.FirstOrDefault(x => x.Name == locationTool.Name);
        Assert.IsNotNull(locationCall, $"Expected '{locationTool.Name}' in the first assistant tool-call turn.");

        FunctionCallContent? dateTimeCall = functionCalls.FirstOrDefault(x => x.Name == dateTimeTool.Name);
        Assert.IsNotNull(dateTimeCall, $"Expected '{dateTimeTool.Name}' in the first assistant tool-call turn.");

        AssertFunctionCall(locationCall!, locationTool);
        AssertFunctionCall(dateTimeCall!, dateTimeTool);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that responses report a length finish reason when output tokens are constrained.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.None)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.None)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.None)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.Low)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.None)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.None)]
    public async Task FinishReason_Length(Provider provider, string modelId, ReasoningEffort reasoningEffort)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            MaxOutputTokens = 16,
            Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low }
        };

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Repeat the word 'alpha' fifty times, separated by spaces.")
        ];

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        AssertUsagePopulated(response.Usage);

        if (!string.IsNullOrWhiteSpace(response.Text))
        {
            Assert.IsTrue(response.Message.Contents.OfType<TextContent>().Any());
        }
    }

    /// <summary>
    /// Verifies that JSON response formatting returns valid JSON object content.
    /// </summary>
    /// <remarks>
    /// Anthropic does not support JSON
    /// </remarks>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini")]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra")]
    [DataRow(Provider.Google, "gemini-3.8-flash")]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash")]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b")]
    public async Task ResponseFormat_Json(Provider provider, string modelId)
    {
        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low },
            ResponseFormat = ChatResponseFormat.Json
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Return a JSON object with keys 'animal' and 'sound' describing a cat.")
        ];

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);

        JsonElement json = AssertJsonTextParses(response);
        Assert.AreEqual(JsonValueKind.Object, json.ValueKind);
        Assert.IsTrue(json.TryGetProperty("animal", out JsonElement animal));
        Assert.AreEqual(JsonValueKind.String, animal.ValueKind);
        Assert.IsTrue(json.TryGetProperty("sound", out JsonElement sound));
        Assert.AreEqual(JsonValueKind.String, sound.ValueKind);

        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that JSON schema response formatting returns content that matches the requested schema.
    /// </summary>
    /// <remarks>
    /// DeepSeek does not support JSON schema format
    /// </remarks>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini")]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra")]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5")]
    [DataRow(Provider.Google, "gemini-3.8-flash")]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b")]
    public async Task ResponseFormat_JsonSchema(Provider provider, string modelId)
    {
        JsonDocument schema = JsonDocument.Parse(
            """
                {
                    "type": "object",
                    "properties": {
                        "animal": {
                            "type": "string"
                        },
                        "legs": {
                            "type": "integer"
                        }
                    },
                    "required": [
                        "animal",
                        "legs"
                    ],
                    "additionalProperties": false
                }
                """);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low },
            ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.RootElement, "animal_fact", "A simple animal fact object")
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Return a small JSON object describing a spider.")
        ];

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);

        JsonElement json = AssertJsonTextParses(response);
        Assert.IsTrue(
            JsonUtil.IsValidAgainstSchema(schema.RootElement, json),
            $"Expected response JSON to conform to the requested schema. Actual JSON: {response.Text}");
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that usage details are mapped onto the response for the specified reasoning effort.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task UsageDetails_Mapped(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort }
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);
        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Message, reasoningEffort);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that reasoning mode changes still produce valid responses across supported settings.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.Low, ReasoningEffort.High)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.Low, ReasoningEffort.High)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.Low, ReasoningEffort.High)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.Low, ReasoningEffort.High)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.Low, ReasoningEffort.High)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Low, ReasoningEffort.ExtraHigh)]
    public async Task ReasoningEffort_ModeBehavior(Provider provider, string modelId, ReasoningEffort firstEffort, ReasoningEffort secondEffort)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Explain why the sky appears blue in two short sentences.")
        ];

        StreamingResponseSummary withoutReasoning = await AssertGetStreamingResponseAsync(
            client,
            input,
            new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = firstEffort }
            }).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, withoutReasoning.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, withoutReasoning.Message, firstEffort);

        StreamingResponseSummary withReasoning = await AssertGetStreamingResponseAsync(
            client,
            input,
            new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = secondEffort }
            }).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, withReasoning.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, withReasoning.Message, secondEffort);
    }

    /// <summary>
    /// Verifies that assistant responses can be replayed in conversation history across turns.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task ConversationHistory_AssistantRoundTrip(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort }
        };

        List<ChatMessage> firstInput =
        [
            await MessageBuilder.CreateUserMessageAsync("The special word is 'green'. Remember it. Answer with one short sentence explaining what this special word signify.")
        ];

        StreamingResponseSummary firstResponse = await AssertGetStreamingResponseAsync(client, firstInput, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, firstResponse.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, firstResponse.Message, reasoningEffort);

        List<ChatMessage> secondInput =
        [
            firstInput[0],
                firstResponse.Message,
                await MessageBuilder.CreateUserMessageAsync("What is the special word?")
        ];

        StreamingResponseSummary secondResponse = await AssertGetStreamingResponseAsync(client, secondInput, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, secondResponse.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, secondResponse.Message, reasoningEffort);
        StringAssert.Contains(secondResponse.Text, "green", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that configured stop sequences truncate the generated response content.
    /// </summary>
    /// <remarks>
    /// OpenRouter and OpenAI/Azure are ignoring stop sequences
    /// </remarks>
    [TestMethod]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    public async Task StopSequences_StopBeforeMarker(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low },
            StopSequences = ["<END>"]
        };

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Return exactly this text and nothing else: alpha<END>omega")
        ];

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.IsFalse(response.Text.Contains("<END>", StringComparison.Ordinal));
        Assert.IsFalse(response.Text.Contains("omega", StringComparison.OrdinalIgnoreCase));
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that image input content is accepted and described in the response.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-v4-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task ImageContent_IsUnderstood(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
        };

        ChatMessage message = await MessageBuilder.CreateUserMessageAsync("Describe this photo");
        message.Contents.Add(this.Resources.JpegDataContent);

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [message], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Message, reasoningEffort);
        AssertUsagePopulated(response.Usage);
        Assert.IsTrue(response.Text.Contains("macaw", StringComparison.OrdinalIgnoreCase) ||
                      response.Text.Contains("parrot", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Verifies that hosted web search annotations are preserved when returned by the provider.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task HostedWebSearch_Annotations(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort },
            Tools = [new HostedWebSearchTool()],
            ToolMode = ChatToolMode.Auto
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.WebSearch], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Message, reasoningEffort);
        AssertUsagePopulated(response.Usage);
        AssertAnnotationsIfPresent(response.Message);
    }

    private static void AssertFunctionCall(ChatMessage message, AIFunctionDeclaration funcDecl)
    {
        FunctionCallContent? functionCall = message.Contents.OfType<FunctionCallContent>().FirstOrDefault(x => x.Name == funcDecl.Name);
        Assert.IsNotNull(functionCall, $"Expected function call '{funcDecl.Name}'.");
        AssertFunctionCall(functionCall!, funcDecl);
    }

    private static void AssertFunctionCall(FunctionCallContent functionCall, AIFunctionDeclaration funcDecl)
    {
        Console.WriteLine($"[{functionCall.Name}]");
        Assert.AreEqual(funcDecl.Name, functionCall.Name);
        Assert.IsFalse(string.IsNullOrEmpty(functionCall.CallId));

        List<string> requiredArgs = JsonUtil.GetSchemaRequiredParameters(funcDecl.JsonSchema);
        foreach (KeyValuePair<string, object?> kvp in functionCall.Arguments ?? new Dictionary<string, object?>())
        {
            Console.WriteLine($"  '{kvp.Key}' = '{kvp.Value}'");
        }

        foreach (string arg in requiredArgs)
        {
            Assert.IsTrue(
                functionCall.Arguments?.ContainsKey(arg) == true,
                $"Expected function call '{funcDecl.Name}' to contain required argument '{arg}'.");
        }
    }

    private static JsonElement AssertJsonTextParses(StreamingResponseSummary response)
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(response.Text), "Expected JSON text content.");

        using JsonDocument document = JsonDocument.Parse(response.Text);
        return document.RootElement.Clone();
    }

    private static void AssertAnnotationsIfPresent(ChatMessage message)
    {
        List<object> annotations = message.Contents
            .OfType<TextContent>()
            .SelectMany(x => x.Annotations?.Cast<object>() ?? [])
            .ToList();

        if (annotations.Count > 0)
        {
            Assert.IsTrue(
                annotations.OfType<CitationAnnotation>().Any(),
                "Expected citation annotations to be preserved on text content when annotations are returned.");
        }
    }

    private static void AssertUsagePopulated(UsageDetails? usage)
    {
        Assert.IsNotNull(usage, "Expected usage details to be populated.");
        Assert.IsTrue(usage!.InputTokenCount is > 0, "Expected a positive input token count.");
        Assert.IsTrue(usage.OutputTokenCount is > 0, "Expected a positive output token count.");

        if (usage.TotalTokenCount is { } totalTokenCount)
        {
            Assert.IsTrue(totalTokenCount >= usage.InputTokenCount + usage.OutputTokenCount);
        }

        if (usage.CachedInputTokenCount is { } cachedInputTokenCount)
        {
            Assert.IsTrue(cachedInputTokenCount >= 0);
        }

        if (usage.ReasoningTokenCount is { } reasoningTokenCount)
        {
            Assert.IsTrue(reasoningTokenCount >= 0);
        }

        if (usage.AdditionalCounts is not null)
        {
            foreach ((string _, long value) in usage.AdditionalCounts)
            {
                Assert.IsTrue(value >= 0);
            }
        }
    }

    private static void AssertMessageContentPresent(IModelInfo modelInfo, ChatMessage message, ReasoningEffort reasoningEffort)
    {
        Assert.IsTrue(message.Contents.Count(x => x is TextContent) > 0);
        Assert.IsFalse(string.IsNullOrEmpty(message.Text));

        if (!modelInfo.Reasoning.IsSupported)
        {
            return;
        }

        if (reasoningEffort == ReasoningEffort.None && modelInfo.Reasoning.CanDisable)
        {
            Assert.IsTrue(string.IsNullOrEmpty(message.ReasoningText));
        }
        else if (message.Contents.Count(x => x is TextReasoningContent) > 0)
        {
            // We should have text and/or encrypted signature
            Assert.IsTrue(
                !string.IsNullOrEmpty(message.ReasoningText) ||
                message.Contents.OfType<TextReasoningContent>().Any(x => !string.IsNullOrEmpty(x.ProtectedData)));
        }
    }

    /// <summary>
    /// Executes one streaming user turn in a conversation and verifies the resulting assistant response.
    /// </summary>
    /// <param name="client">The chat client under test.</param>
    /// <param name="modelInfo">The model configuration used to interpret the response.</param>
    /// <param name="reasoningEffort">The reasoning effort requested for the turn.</param>
    /// <param name="input">The mutable conversation history.</param>
    /// <param name="options">The chat options used for the request.</param>
    /// <param name="turn">The turn prompt and expected response fragment.</param>
    /// <returns>The assistant message to append to subsequent conversation history.</returns>
    private static async Task<ChatMessage> ExecuteConversationTurnAsync(
        IChatClient client,
        IModelInfo modelInfo,
        ReasoningEffort reasoningEffort,
        List<ChatMessage> input,
        ChatOptions options,
        ConversationTurnExpectation turn)
    {
        PrintUserPrompt(turn.Prompt);
        input.Add(new ChatMessage(ChatRole.User, turn.Prompt));

        StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
        AssertUsagePopulated(response.Usage);
        StringAssert.Contains(response.Text, turn.ExpectedSubstring, StringComparison.OrdinalIgnoreCase);

        return response.Message;
    }

    private static async Task<StreamingResponseSummary> AssertGetStreamingResponseAsync(
        IChatClient client,
        List<ChatMessage> input,
        ChatOptions? options,
        CancellationToken cancellation = default)
    {
        StreamingResponseSummary response = new StreamingResponseSummary();

        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(input, options, cancellation).ConfigureAwait(false))
        {
            response.Add(update);
        }

        PrintResponseText(response);
        AssertBasicResponseMetadata(response);
        Assert.AreEqual(1, response.FinishReasonCount);
        return response;
    }

    private static void AssertBasicResponseMetadata(StreamingResponseSummary response)
    {
        Assert.IsTrue(response.Updates.Count > 0, "Expected at least one streaming response update.");
        Assert.IsNotNull(response.CreatedAt);
        Assert.IsNotNull(response.FinishReason);
        Assert.IsFalse(string.IsNullOrEmpty(response.ModelId));
        Assert.IsFalse(string.IsNullOrEmpty(response.ResponseId));
        Assert.IsNotNull(response.Usage?.InputTokenCount);
        Assert.IsNotNull(response.Usage?.OutputTokenCount);
    }

    private static void PrintResponseText(StreamingResponseSummary response)
    {
        if (!string.IsNullOrEmpty(response.Message.ReasoningText))
        {
            Console.WriteLine("[REASONING]");
            Console.WriteLine(response.Message.ReasoningText);
        }

        if (!string.IsNullOrEmpty(response.Message.Text))
        {
            Console.WriteLine("[AGENT]");
            Console.WriteLine(response.Message.Text);
        }
    }

    private static void PrintUserPrompt(string prompt)
    {
        Console.WriteLine("[USER]");
        Console.WriteLine(prompt);
    }

    private static string DescribeToolSequence(IReadOnlyList<string> toolNames)
    {
        return toolNames.Count == 0 ? "<none>" : string.Join(" -> ", toolNames);
    }

    /// <summary>
    /// Represents a single user turn and the response fragment that should appear in the assistant reply.
    /// </summary>
    /// <param name="Prompt">The user prompt to send.</param>
    /// <param name="ExpectedSubstring">The substring expected in the assistant response text.</param>
    private sealed record ConversationTurnExpectation(string Prompt, string ExpectedSubstring);

    private sealed class StreamingResponseSummary
    {
        public StreamingResponseSummary()
        {
            this.Message = new ChatMessage(ChatRole.Assistant, []);
        }

        public List<ChatResponseUpdate> Updates { get; } = [];

        public ChatMessage Message { get; }

        public ChatFinishReason? FinishReason { get; private set; }

        public int FinishReasonCount { get; private set; }

        public UsageDetails? Usage { get; private set; }

        public string? ModelId { get; private set; }

        public string? ResponseId { get; private set; }

        public DateTimeOffset? CreatedAt { get; private set; }

        public string Text => this.Message.Text;

        public void Add(ChatResponseUpdate update)
        {
            this.Updates.Add(update);

            this.ModelId ??= update.ModelId;
            this.ResponseId ??= update.ResponseId;
            this.CreatedAt ??= update.CreatedAt;

            if (update.FinishReason is { } finishReason)
            {
                this.FinishReason = finishReason;
                this.FinishReasonCount++;
            }

            foreach (AIContent content in update.Contents)
            {
                if (content is UsageContent usageContent)
                {
                    this.Usage = usageContent.Details;
                    continue;
                }

                if (content is FunctionCallContent functionCall)
                {
                    this.Message.Contents.Add(functionCall);
                    continue;
                }

                if (content is TextContent text)
                {
                    TextContent? tc = this.Message.Contents.OfType<TextContent>().FirstOrDefault();
                    if (tc is null)
                    {
                        this.Message.Contents.Add(text);
                    }
                    else
                    {
                        tc.Text += text.Text;
                    }

                    continue;
                }

                if (content is TextReasoningContent reasoning)
                {
                    TextReasoningContent? trc = this.Message.Contents.OfType<TextReasoningContent>().FirstOrDefault();
                    if (trc is null)
                    {
                        this.Message.Contents.Add(reasoning);
                    }
                    else
                    {
                        trc.Text += reasoning.Text;
                        trc.ProtectedData = reasoning.ProtectedData;
                    }

                    continue;
                }

                if (update.Role == ChatRole.Tool)
                {
                    continue;
                }

                this.Message.Contents.Add(content);
            }

        }
    }
}