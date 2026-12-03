using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Extensions;
using Simulacrum.AI.Integration.Tests.Tools;
using Simulacrum.AI.Utilities;
using GoogleGroundingMetadata = Google.GenAI.Types.GroundingMetadata;

namespace Simulacrum.AI.Integration.Tests;

[TestClass]
public sealed class ChatClientResponseTests : IntegrationTestsBase
{
    /// <summary>
    /// Verifies that a basic ping request succeeds when no chat options are supplied.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini")]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra")]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5")]
    [DataRow(Provider.Google, "gemini-3.8-flash")]
    [DataRow(Provider.DeepSeek, "deepseek-flash")]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b")]
    public async Task Ping_NullOptions(Provider provider, string modelId)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Ping], options: null).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.IsTrue(response.Messages[0].Contents.Count(x => x is TextContent) > 0);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task Prompt_OptionsReasoning(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput }
        };

        ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Messages[0], reasoningEffort);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task Prompt_OptionsInstructions(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            Instructions = $"Begin your answer with the literal text {InstructionsMarker}. Do not format the prefix."
        };

        ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Archimedes], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertInstructionPrefix(response.Text, InstructionsMarker);
        AssertMessageContentPresent(client.ModelInfo!, response.Messages[0], reasoningEffort);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task Prompt_OptionsSystemMessage(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput }
        };

        List<ChatMessage> input = [
            MessageBuilder.CreateSystemPrompt($"Begin your answer with the literal text {SystemMessageMarker}. Do not format the prefix."),
            TestPrompt.Archimedes
        ];

        ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertInstructionPrefix(response.Text, SystemMessageMarker);
        AssertMessageContentPresent(client.ModelInfo!, response.Messages[0], reasoningEffort);
        AssertUsagePopulated(response.Usage);
    }

    /// <summary>
    /// Verifies that a multi-turn conversation can be continued by replaying prior assistant responses.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task Conversation_MultipleTurns(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput }
        };

        List<ChatMessage> input = [];
        List<ConversationTurnExpectation> turns =
        [
            new("Explain Newton's first law in one paragraph. In particular, how it relates to inertia.", "inertia"),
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task ToolCall_Single_WithArguments(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);
        WebSearchTool webSearchTool = new WebSearchTool();

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort },
            ToolMode = new AutoChatToolMode(),
            Tools = [webSearchTool]
        };

        ChatMessage prompt = MessageBuilder.CreateSystemPrompt("Search the web for the latest iPhone version specs.");

        ChatResponse response = await AssertGetResponseAsync(client, [prompt], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        AssertFunctionCall(response.Messages[0], webSearchTool);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task ToolCall_Single_NoArguments(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);
        LocationTool locationTool = new LocationTool();

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            ToolMode = new AutoChatToolMode(),
            Tools = [locationTool]
        };

        ChatMessage prompt = MessageBuilder.CreateSystemPrompt("What are my current location coordinates?");

        ChatResponse response = await AssertGetResponseAsync(client, [prompt], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        AssertFunctionCall(response.Messages[0], locationTool);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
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
            Longitude = -122.0326
        };

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            ToolMode = new AutoChatToolMode(),
            Tools = [locationTool, dateTimeTool, weatherTool]
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        // We should do at least two turns here:
        // 1) LLM will call location and datetime tools (in parallel, under normal circumstances)
        // 2) LLM will call the weather tool passing in location and datetime.
        // 3) LLM will produce final response after receiving weather tool result.
        List<ChatMessage> input = [
            await MessageBuilder.CreateUserMessageAsync("What weather at my current location will look like today? Include the weather condition and the temperature in degrees Celsius.")
        ];

        for (int turn = 1; turn <= maxTurns; turn++)
        {
            ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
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
                AssertMessageContentPresent(client.ModelInfo!, response.Messages[0], reasoningEffort);
                AssertWeatherResult(response.Text);
                return;
            }

            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);

            // Ensure we have tool calls and add message to input/history
            List<FunctionCallContent> functionCalls = response.Messages[0].Contents.OfType<FunctionCallContent>().ToList();
            Assert.IsTrue(functionCalls.Count > 0, $"Expected at least one function call on turn {turn}.");
            input.Add(response.Messages[0]);

            bool hadLocationBeforeTurn = sawLocationCall;
            bool hadDateTimeBeforeTurn = sawDateTimeCall;
            List<AIContent> contents = new List<AIContent>();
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
                    AssertWeatherArguments(functionCall, fixedDate, locationInfo);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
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

        ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);

        List<FunctionCallContent> functionCalls = response.Messages[0].Contents.OfType<FunctionCallContent>().ToList();
        Assert.IsTrue(functionCalls.Count >= 2, "Expected at least location and datetime tool calls in the same assistant turn.");

        FunctionCallContent? locationCall = functionCalls.FirstOrDefault(x => x.Name == locationTool.Name);
        Assert.IsNotNull(locationCall, $"Expected '{locationTool.Name}' in the first assistant tool-call turn.");

        FunctionCallContent? dateTimeCall = functionCalls.FirstOrDefault(x => x.Name == dateTimeTool.Name);
        Assert.IsNotNull(dateTimeCall, $"Expected '{dateTimeTool.Name}' in the first assistant tool-call turn.");

        AssertFunctionCall(locationCall, locationTool);
        AssertFunctionCall(dateTimeCall, dateTimeTool);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.None)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.None)]
    public async Task FinishReason_Length(Provider provider, string modelId, ReasoningEffort reasoningEffort)
    {
        ChatOptions options = new ChatOptions
        {
            MaxOutputTokens = 16,
            Reasoning = new ReasoningOptions { Effort = reasoningEffort }
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Repeat the word 'alpha' fifty times, separated by spaces.")
        ];

        ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        AssertUsagePopulated(response.Usage);

        if (!string.IsNullOrWhiteSpace(response.Text))
        {
            Assert.IsTrue(response.Messages[0].Contents.OfType<TextContent>().Any());
        }
    }

    /// <summary>
    /// Verifies that JSON response formatting returns valid JSON object content.
    /// </summary>
    /// <remarks>
    /// Messages API only supports JSON schema. Can't use OpenRouter provider here.
    /// </remarks>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini")]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra")]
    [DataRow(Provider.Google, "gemini-3.8-flash")]
    [DataRow(Provider.DeepSeek, "deepseek-flash")]
    public async Task ResponseFormat_Json(Provider provider, string modelId)
    {
        
        ChatOptions options = new ChatOptions
        {
            ResponseFormat = ChatResponseFormat.Json
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Return a JSON object with keys 'animal' and 'sound' describing a cat.")
        ];

        ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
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
            ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.RootElement, "animal_fact", "A simple animal fact object")
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Return a small JSON object describing a spider.")
        ];

        ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);

        JsonElement json = AssertJsonTextParses(response);
        Assert.IsTrue(
            JsonUtil.IsValidAgainstSchema(schema.RootElement, json),
            $"Expected response JSON to conform to the requested schema. Actual JSON: {response.Text}");
    }

    /// <summary>
    /// Verifies that hosted web search annotations are preserved when returned by the provider.
    /// </summary>
    /// <remarks>
    /// DeepSeek doesn't have web_search tool
    /// </remarks>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-4-hydrogen", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task HostedWebSearch_Annotations(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            Tools = [new HostedWebSearchTool()],
            ToolMode = ChatToolMode.Auto
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.WebSearch], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Messages[0], reasoningEffort);
        AssertValidCitationsWhenReturned(response.Messages[0]);
    }

    /// <summary>
    /// Verifies that usage details are mapped onto the response for the specified reasoning effort.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task UsageDetails_Mapped(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput }
        };

        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Messages[0], reasoningEffort);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.Low, ReasoningEffort.High)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Low, ReasoningEffort.ExtraHigh)]
    public async Task ReasoningEffort_ModeBehavior(Provider provider, string modelId, ReasoningEffort firstEffort, ReasoningEffort secondEffort)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Explain why the sky appears blue in two short sentences.")
        ];

        ChatResponse withoutReasoning = await AssertGetResponseAsync(
            client,
            input,
            new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = firstEffort, Output = ReasoningOutput.Full }
            }).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, withoutReasoning.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, withoutReasoning.Messages[0], firstEffort);

        ChatResponse withReasoning = await AssertGetResponseAsync(
            client,
            input,
            new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = secondEffort, Output = ReasoningOutput.Full }
            }).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, withReasoning.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, withReasoning.Messages[0], secondEffort);
    }

    /// <summary>
    /// Verifies that assistant responses can be replayed in conversation history across turns.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.ExtraHigh, ReasoningOutput.Full)]
    public async Task ConversationHistory_AssistantRoundTrip(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput }
        };

        List<ChatMessage> firstInput =
        [
            await MessageBuilder.CreateUserMessageAsync("The special word is 'green'. Remember it. Answer with one short sentence explaining what the special word signify.")
        ];

        ChatResponse firstResponse = await AssertGetResponseAsync(client, firstInput, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, firstResponse.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, firstResponse.Messages[0], reasoningEffort);

        List<ChatMessage> secondInput =
        [
            firstInput[0],
            firstResponse.Messages[0],
            await MessageBuilder.CreateUserMessageAsync("What is the special word?")
        ];

        ChatResponse secondResponse = await AssertGetResponseAsync(client, secondInput, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, secondResponse.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, secondResponse.Messages[0], reasoningEffort);
        StringAssert.Contains(secondResponse.Messages[0].Text, "green", StringComparison.OrdinalIgnoreCase);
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
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task StopSequences_StopBeforeMarker(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        using IChatClient client = this.CreateChatClient(provider, modelId);

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
            StopSequences = ["<END>"]
        };

        List<ChatMessage> input =
        [
            await MessageBuilder.CreateUserMessageAsync("Return exactly this text and nothing else: alpha<END>omega")
        ];

        ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        Assert.IsFalse(response.Text.Contains("<END>", StringComparison.Ordinal));
        Assert.IsFalse(response.Text.Contains("omega", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Verifies that image input content is accepted and described in the response.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.DeepSeek, "deepseek-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task ImageContent_IsUnderstood(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        await this.Test_DataContentPrompt(
            provider,
            modelId,
            reasoningEffort,
            reasoningOutput,
            [this.Resources.JpegDataContent],
            "Describe this photo",
            ["macaw", "parrot", "bird"]).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies that PDF input content is accepted and described in the response.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.High, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task PdfContent_IsUnderstood(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        await this.Test_DataContentPrompt(
            provider,
            modelId,
            reasoningEffort,
            reasoningOutput,
            [this.Resources.PdfDataContent],
            "What is the origin of the text in the document?",
            ["Declaration of Independence"]).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies that DOCX input content is accepted and described in the response.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task DocxContent_IsUnderstood(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        await this.Test_DataContentPrompt(
            provider,
            modelId,
            reasoningEffort,
            reasoningOutput,
            [this.Resources.DocxDataContent],
            "What is the origin of the text in the document?",
            ["Declaration of Independence"]).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies that XLSX input content is accepted and described in the response.
    /// </summary>
    [TestMethod]
    [DataRow(Provider.Azure, "gpt-5.4-mini", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.OpenAI, "gpt-6.1-terra", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Anthropic, "claude-haiku-5-5", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.Google, "gemini-3.8-flash", ReasoningEffort.Medium, ReasoningOutput.Full)]
    [DataRow(Provider.OpenRouter, "qwen/qwen3.8-27b", ReasoningEffort.Medium, ReasoningOutput.Full)]
    public async Task XlsxContent_IsUnderstood(Provider provider, string modelId, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
    {
        await this.Test_DataContentPrompt(
            provider,
            modelId,
            reasoningEffort,
            reasoningOutput,
            this.Resources.XlsxDataContent,
            "Summarize this table",
            ["United States", "Great Britain"]).ConfigureAwait(false);
    }


    /// <summary>
    /// Verifies that input data content is accepted and described in the response.
    /// </summary>
    private async Task Test_DataContentPrompt(
        Provider provider,
        string modelId,
        ReasoningEffort reasoningEffort,
        ReasoningOutput reasoningOutput,
        List<DataContent> dataContents,
        string userPrompt,
        List<string> expectedResponse)
    {
        IChatClient client = this.CreateChatClient(provider, modelId);
        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = reasoningEffort, Output = reasoningOutput },
        };

        ChatMessage message = await MessageBuilder.CreateUserMessageAsync(userPrompt);
        foreach (DataContent dataContent in dataContents)
        {
            message.Contents.Add(dataContent);
        }

        ChatResponse response = await AssertGetResponseAsync(client, [message], options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(client.ModelInfo!, response.Messages[0], reasoningEffort);
        AssertUsagePopulated(response.Usage);
        string responseText = response.Text;
        Assert.IsTrue(expectedResponse.Any(x => responseText.Contains(x, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Verifies that the specified message contains a function call for the declared tool.
    /// </summary>
    /// <param name="message">The assistant message to inspect.</param>
    /// <param name="funcDecl">The function declaration that should be present.</param>
    private static void AssertFunctionCall(ChatMessage message, AIFunctionDeclaration funcDecl)
    {
        FunctionCallContent? functionCall = message.Contents.OfType<FunctionCallContent>().FirstOrDefault(x => x.Name == funcDecl.Name);
        Assert.IsNotNull(functionCall, $"Expected function call '{funcDecl.Name}'.");
        AssertFunctionCall(functionCall!, funcDecl);
    }

    /// <summary>
    /// Verifies that a function call matches the declared tool metadata and required arguments.
    /// </summary>
    /// <param name="functionCall">The function call to inspect.</param>
    /// <param name="funcDecl">The function declaration that defines the expected schema.</param>
    private static void AssertFunctionCall(FunctionCallContent functionCall, AIFunctionDeclaration funcDecl)
    {
        Console.WriteLine($"[{functionCall.Name}]");
        Assert.AreEqual(funcDecl.Name, functionCall.Name);
        Assert.IsFalse(string.IsNullOrEmpty(functionCall.CallId));
        AssertFunctionArgumentsMatchSchema(functionCall, funcDecl);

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

    /// <summary>
    /// Parses the response text as JSON and returns the root element.
    /// </summary>
    /// <param name="response">The response containing JSON text.</param>
    /// <returns>The parsed JSON root element.</returns>
    private static JsonElement AssertJsonTextParses(ChatResponse response)
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(response.Text), "Expected JSON text content.");

        using JsonDocument document = JsonDocument.Parse(response.Text);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Verifies that usage details contain the expected token accounting values.
    /// </summary>
    /// <param name="usage">The usage details to inspect.</param>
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

    /// <summary>
    /// Verifies that a message contains visible content and any supported reasoning content.
    /// </summary>
    /// <param name="modelInfo">The model configuration used to interpret reasoning support.</param>
    /// <param name="message">The message to inspect.</param>
    /// <param name="reasoningEffort">The requested reasoning effort.</param>
    private static void AssertMessageContentPresent(IModelInfo modelInfo, ChatMessage message, ReasoningEffort reasoningEffort)
    {
        Assert.IsTrue(message.Contents.Count(x => x is TextContent) > 0);
        Assert.IsFalse(string.IsNullOrEmpty(message.Text));

        if (!modelInfo.Reasoning.IsSupported)
        {
            return;
        }

        // If model allows disabling reasoning - we should not see any reasoning text.
        // We can't really force thinking model to produce reasoning text: it might or might not be there.
        if (reasoningEffort == ReasoningEffort.None && modelInfo.Reasoning.CanDisable)
        {
            // Gemini can still return encrypted reasoning signature without summary text.
            // We can't rely on absence of reasoning content and instead making sure there's no text.
            Assert.IsTrue(string.IsNullOrEmpty(message.ReasoningText));
            //Assert.IsTrue(message.Contents.Count(x => x is TextReasoningContent) == 0);
        }
    }

    /// <summary>
    /// Executes one user turn in a conversation and verifies the resulting assistant response.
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
        input.Add(new ChatMessage(ChatRole.User, turn.Prompt));

        ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
        Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
        AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
        AssertUsagePopulated(response.Usage);
        StringAssert.Contains(response.Text, turn.ExpectedSubstring, StringComparison.OrdinalIgnoreCase);

        return response.Messages[0];
    }

    /// <summary>
    /// Gets response and assert basic response consistency.
    /// </summary>
    /// <param name="client">Chat client.</param>
    /// <param name="input">Input prompt.</param>
    /// <param name="options">Chat options.</param>
    /// <param name="cancellation">Cancellation token.</param>
    /// <returns>Response summary object.</returns>
    private static async Task<ChatResponse> AssertGetResponseAsync(
        IChatClient client,
        List<ChatMessage> input,
        ChatOptions? options,
        CancellationToken cancellation = default)
    {
        string? prompt = input.LastOrDefault()?.Text;
        if (!string.IsNullOrEmpty(prompt))
        {
            PrintUserPrompt(prompt);
        }

        ChatResponse response = await client.GetResponseAsync(input, options, cancellation).ConfigureAwait(false);
        PrintResponseText(response);

        AssertBasicResponseMetadata(response, (client.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata)?.ProviderName);

        return response;
    }

    /// <summary>
    /// Verifies that a response includes the expected non-content metadata fields.
    /// </summary>
    /// <param name="response">The response to inspect.</param>
    /// <param name="providerName">The hosting provider reported by the client.</param>
    internal static void AssertBasicResponseMetadata(ChatResponse response, string? providerName)
    {
        Assert.IsNotNull(response.CreatedAt);
        Assert.IsNotNull(response.FinishReason);
        Assert.IsFalse(string.IsNullOrEmpty(response.ModelId));
        Assert.IsFalse(string.IsNullOrEmpty(response.ResponseId));
        Assert.IsNotNull(response.Usage?.InputTokenCount);
        Assert.IsNotNull(response.Usage?.OutputTokenCount);
        Assert.AreEqual(1, response.Messages.Count);
        Assert.AreEqual(ChatRole.Assistant, response.Messages[0].Role);

        bool isGoogle = providerName == nameof(Provider.Google);
        if (isGoogle && response.Messages[0].Contents.Any(content => content is WebSearchToolCallContent or WebSearchToolResultContent))
        {
            AssertGoogleSearchMetadata(response);
        }

        foreach (AIContent content in response.Messages[0].Contents.Where(x => x is not TextContent && x is not TextReasoningContent))
        {
            // Google synthesizes informational search entries from grounding metadata;
            // they have no native content part. Other non-text content remains native-backed.
            if (isGoogle && (content is WebSearchToolCallContent or WebSearchToolResultContent))
            {
                continue;
            }

            Assert.IsNotNull(content.RawRepresentation, $"Expected native representation for {content.GetType().Name}.");
        }
    }

    private static void AssertGoogleSearchMetadata(ChatResponse response)
    {
        WebSearchToolCallContent[] calls = response.Messages[0].Contents.OfType<WebSearchToolCallContent>().ToArray();
        WebSearchToolResultContent[] results = response.Messages[0].Contents.OfType<WebSearchToolResultContent>().ToArray();
        Assert.HasCount(1, calls);
        Assert.HasCount(1, results);
        WebSearchToolCallContent call = calls[0];
        WebSearchToolResultContent result = results[0];
        Assert.IsFalse(string.IsNullOrWhiteSpace(call.CallId));
        Assert.AreEqual(call.CallId, result.CallId);

        Assert.IsNotNull(response.AdditionalProperties);
        Assert.IsTrue(response.AdditionalProperties.TryGetValue("google.grounding_metadata", out object? value));
        Assert.IsInstanceOfType<List<GoogleGroundingMetadata>>(value);
        List<GoogleGroundingMetadata> grounding = (List<GoogleGroundingMetadata>)value;
        Assert.IsNotEmpty(grounding);

        Assert.IsNotNull(call.Queries);
        CollectionAssert.AreEqual(
            grounding.SelectMany(metadata => metadata.WebSearchQueries ?? []).Where(query => query is not null)
                .Distinct(StringComparer.Ordinal).ToArray(),
            call.Queries.ToArray(), "Search queries must match retained grounding metadata.");

        var sources = grounding.SelectMany(metadata => metadata.GroundingChunks ?? [])
            .Where(chunk => chunk?.Web is not null)
            .DistinctBy(chunk => (chunk.Web!.Uri, chunk.Web.Title))
            .Where(chunk => Uri.TryCreate(chunk.Web!.Uri, UriKind.Absolute, out _)).ToArray();
        Assert.IsNotNull(result.Outputs);
        Assert.HasCount(sources.Length, result.Outputs);
        UriContent[] outputs = result.Outputs.OfType<UriContent>().ToArray();
        Assert.HasCount(sources.Length, outputs);
        for (int index = 0; index < sources.Length; index++)
        {
            Assert.AreEqual(new Uri(sources[index].Web!.Uri!), outputs[index].Uri);
            Assert.IsNotNull(outputs[index].AdditionalProperties);
            Assert.IsTrue(outputs[index].AdditionalProperties!.TryGetValue("title", out object? title));
            Assert.AreEqual(sources[index].Web!.Title, title);
        }

        var entryPoint = grounding.Select(metadata => metadata.SearchEntryPoint).LastOrDefault(entry => entry is not null);
        if (entryPoint is not null)
        {
            Assert.IsNotNull(result.AdditionalProperties);
            Assert.IsTrue(result.AdditionalProperties.TryGetValue("google.search_entry_point", out object? entry));
            Assert.AreSame(entryPoint, entry);
        }
    }

    /// <summary>
    /// Writes user prompt to the console.
    /// </summary>
    /// <param name="prompt">The user prompt to print.</param>
    private static void PrintUserPrompt(string prompt)
    {
        Console.WriteLine("[USER]");
        Console.WriteLine(prompt);
    }

    /// <summary>
    /// Writes reasoning and assistant text content from the response to the console.
    /// </summary>
    /// <param name="response">The response to print.</param>
    private static void PrintResponseText(ChatResponse response)
    {
        string reason = response.Messages[0].ReasoningText;
        string text = response.Messages[0].Text;

        if (!string.IsNullOrEmpty(reason))
        {
            Console.WriteLine("[REASONING]");
            Console.WriteLine(reason);
        }

        if (!string.IsNullOrEmpty(text))
        {
            Console.WriteLine("[AGENT]");
            Console.WriteLine(text);
        }
    }

    /// <summary>
    /// Formats the observed tool invocation order for assertion messages.
    /// </summary>
    /// <param name="toolNames">The tool names to format.</param>
    /// <returns>A readable representation of the tool invocation sequence.</returns>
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
}