using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests
{
    /// <summary>
    /// Provides shared response behavior tests for chat provider implementations.
    /// </summary>
    public abstract class GetResponseTestsBase
    {
        private readonly TestResources resources = new TestResources();
        private readonly Provider providerType;

        /// <summary>
        /// Initializes a new instance of the <see cref="GetResponseTestsBase"/> class.
        /// </summary>
        /// <param name="provider">The provider under test.</param>
        protected GetResponseTestsBase(Provider provider)
        {
            this.providerType = provider;
        }

        /// <summary>
        /// Verifies that a basic ping request succeeds when no chat options are supplied.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_Ping_NullOptions(IModelInfo modelInfo)
        {
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Ping], options: null).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.IsTrue(response.Messages[0].Contents.Count(x => x is TextContent) > 0);
            Assert.IsFalse(string.IsNullOrEmpty(response.Text));
            AssertUsagePopulated(response.Usage);
        }

        /// <summary>
        /// Verifies that a prompt succeeds with default chat options for the specified reasoning effort.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_Prompt_OptionsDefault(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }

        /// <summary>
        /// Verifies that prompt instructions are honored for the specified reasoning effort.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_Prompt_OptionsInstructions(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
                Instructions = "Always speak like you are a pirate."
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Archimedes], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }

        /// <summary>
        /// Verifies that a system message in the input history is processed correctly.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_Prompt_OptionsSystemMessage(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            List<ChatMessage> input = [
                MessageBuilder.CreateSystemPrompt("Always speak like you are a pirate."),
                TestPrompt.Archimedes
            ];

            ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }


        /// <summary>
        /// Verifies that a multi-turn conversation can be continued by replaying prior assistant responses.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_Conversation_MultipleTurns(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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
                    modelInfo,
                    reasoningEffort,
                    input,
                    options,
                    turn).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Verifies that a single tool call with arguments is emitted when appropriate.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_ToolCall_Single_WithArguments(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            WebSearchTool webSearchTool = new WebSearchTool();

            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
                ToolMode = new AutoChatToolMode(),
                Tools = [webSearchTool]
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatMessage prompt = MessageBuilder.CreateSystemPrompt("Search the web for the latest iPhone version specs.");

            ChatResponse response = await AssertGetResponseAsync(client, [prompt], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
            AssertFunctionCall(response.Messages[0], webSearchTool);
            AssertUsagePopulated(response.Usage);
        }

        /// <summary>
        /// Verifies that a single tool call without arguments is emitted when appropriate.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_ToolCall_Single_NoArguments(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            LocationTool locationTool = new LocationTool();

            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
                ToolMode = new AutoChatToolMode(),
                Tools = [locationTool]
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatMessage prompt = MessageBuilder.CreateSystemPrompt("What are my current location coordinates?");

            ChatResponse response = await AssertGetResponseAsync(client, [prompt], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
            AssertFunctionCall(response.Messages[0], locationTool);
            AssertUsagePopulated(response.Usage);
        }

        /// <summary>
        /// Verifies that multi-turn tool calling preserves the expected execution order and completes successfully.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_ToolCall_MultipleTurns(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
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
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
                ToolMode = new AutoChatToolMode(),
                Tools = [locationTool, dateTimeTool, weatherTool]
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            // We should do at least two turns here:
            // 1) LLM will call location and datetime tools (in parallel, under normal circumstances)
            // 2) LLM will call the weather tool passing in location and datetime.
            // 3) LLM will produce final response after receiving weather tool result.
            List<ChatMessage> input = [
                await MessageBuilder.CreateUserMessageAsync("What weather at my current location will look like today?")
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
                    AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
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
        /// Verifies that responses report a length finish reason when output tokens are constrained.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_LengthFinishReason(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                MaxOutputTokens = 16,
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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
        /// Verifies that multiple tool calls can be emitted within a single assistant turn.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_ToolCall_MultipleCalls_SameAssistantTurn(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            LocationTool locationTool = new LocationTool();
            DateTimeTool dateTimeTool = new DateTimeTool();
            WeatherTool weatherTool = new WeatherTool();

            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
                ToolMode = new AutoChatToolMode(),
                Tools = [locationTool, dateTimeTool, weatherTool]
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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
        /// Verifies that JSON response formatting returns valid JSON object content.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_ResponseFormat_Json(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None },
                ResponseFormat = ChatResponseFormat.Json
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task  Test_ResponseFormat_JsonSchema(IModelInfo modelInfo)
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
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None },
                ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.RootElement, "animal_fact", "A simple animal fact object")
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_HostedWebSearch_Annotations(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
                Tools = [new HostedWebSearchTool()],
                ToolMode = ChatToolMode.Auto
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.WebSearch], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
            AssertAnnotationsIfPresent(response.Messages[0]);
        }

        /// <summary>
        /// Verifies that usage details are mapped onto the response for the specified reasoning effort.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_UsageDetails_Mapped(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatResponse response = await AssertGetResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }

        /// <summary>
        /// Verifies that reasoning mode changes still produce valid responses across supported settings.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_ReasoningEffort_ModeBehavior(IModelInfo modelInfo)
        {
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            List<ChatMessage> input =
            [
                await MessageBuilder.CreateUserMessageAsync("Explain why the sky appears blue in two short sentences.")
            ];

            ChatResponse withoutReasoning = await AssertGetResponseAsync(
                client,
                input,
                new ChatOptions
                {
                    Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None }
                }).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, withoutReasoning.FinishReason);
            AssertMessageContentPresent(modelInfo, withoutReasoning.Messages[0], ReasoningEffort.None);

            ChatResponse withReasoning = await AssertGetResponseAsync(
                client,
                input,
                new ChatOptions
                {
                    Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High }
                }).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, withReasoning.FinishReason);
            AssertMessageContentPresent(modelInfo, withReasoning.Messages[0], ReasoningEffort.High);
        }

        /// <summary>
        /// Verifies that assistant responses can be replayed in conversation history across turns.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_ConversationHistory_AssistantRoundTrip(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            List<ChatMessage> firstInput =
            [
                await MessageBuilder.CreateUserMessageAsync("The secret word is 'green'. Remember it. Answer with one short sentence explaining what the secret word signify.")
            ];

            ChatResponse firstResponse = await AssertGetResponseAsync(client, firstInput, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, firstResponse.FinishReason);
            AssertMessageContentPresent(modelInfo, firstResponse.Messages[0], reasoningEffort);

            List<ChatMessage> secondInput =
            [
                firstInput[0],
                firstResponse.Messages[0],
                await MessageBuilder.CreateUserMessageAsync("What is the secret word?")
            ];

            ChatResponse secondResponse = await AssertGetResponseAsync(client, secondInput, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, secondResponse.FinishReason);
            AssertMessageContentPresent(modelInfo, secondResponse.Messages[0], reasoningEffort);
            StringAssert.Contains(secondResponse.Messages[0].Text, "green", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that developer-role input messages are accepted and influence the response.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_DeveloperRole_Input(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            List<ChatMessage> input =
            [
                new ChatMessage(ChatRoles.Developer, [new TextContent("Answer in one short sentence and mention the word 'developer'.")]),
                await MessageBuilder.CreateUserMessageAsync("What role guided this response?")
            ];

            ChatResponse response = await AssertGetResponseAsync(client, input, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Messages[0], ReasoningEffort.None);
            StringAssert.Contains(response.Text, "developer", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Verifies that configured stop sequences truncate the generated response content.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_StopSequences(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None },
                StopSequences = ["<END>"]
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected Task Test_ImageContent(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            return this.Test_DataContentPrompt(
                modelInfo,
                reasoningEffort,
                [this.resources.JpegDataContent],
                "Describe this photo",
                ["macaw", "parrot", "bird"]);
        }

        /// <summary>
        /// Verifies that PDF input content is accepted and described in the response.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected Task Test_PdfContent(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            return this.Test_DataContentPrompt(
                modelInfo,
                reasoningEffort,
                [this.resources.PdfDataContent],
                "Summarize this document",
                ["Declaration of Independence"]);
        }

        /// <summary>
        /// Verifies that DOCX input content is accepted and described in the response.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected Task Test_DocxContent(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            return this.Test_DataContentPrompt(
                modelInfo,
                reasoningEffort,
                [this.resources.DocxDataContent],
                "Summarize this document",
                ["Declaration of Independence"]);
        }

        /// <summary>
        /// Verifies that XLSX input content is accepted and described in the response.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected Task Test_XlsxContent(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            return this.Test_DataContentPrompt(
                modelInfo,
                reasoningEffort,
                this.resources.XlsxDataContent,
                "Summarize this table",
                ["United States", "Great Britain"]);
        }

        /// <summary>
        /// Verifies that input data content is accepted and described in the response.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <param name="dataContents">The data contents to include in the message.</param>
        /// <param name="userPrompt">The user prompt to include in the message.</param>
        /// <param name="expectedResponse">The list of substrings expected in the response.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        private async Task Test_DataContentPrompt(
            IModelInfo modelInfo,
            ReasoningEffort reasoningEffort,
            List<DataContent> dataContents,
            string userPrompt,
            List<string> expectedResponse)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatMessage message = await MessageBuilder.CreateUserMessageAsync(userPrompt);
            foreach (DataContent dataContent in dataContents)
            {
                message.Contents.Add(dataContent);
            }
            
            ChatResponse response = await AssertGetResponseAsync(client, [message], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Messages[0], reasoningEffort);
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
        /// Verifies that citation annotations are preserved when text annotations are present.
        /// </summary>
        /// <param name="message">The message to inspect.</param>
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

            if (reasoningEffort == ReasoningEffort.None && modelInfo.Reasoning.CanDisable)
            {
                // Gemini can still return encrypted reasoning signature without summary text.
                // We can't rely on absence of reasoning content and instead making sure there's no text.
                Assert.IsTrue(string.IsNullOrEmpty(message.ReasoningText));
                //Assert.IsTrue(message.Contents.Count(x => x is TextReasoningContent) == 0);
            }
            else
            {
                // We can't be certain that model will output reasoning for sure
                if (message.Contents.Count(x => x is TextReasoningContent) > 0)
                {
                    Assert.IsFalse(string.IsNullOrEmpty(message.ReasoningText));
                }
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
            PrintUserPrompt(turn.Prompt);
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
            ChatResponse response = await client.GetResponseAsync(input, options, cancellation).ConfigureAwait(false);
            PrintResponseText(response);

            AssertBasicResponseMetadata(response);

            return response;
        }

        /// <summary>
        /// Verifies that a response includes the expected non-content metadata fields.
        /// </summary>
        /// <param name="response">The response to inspect.</param>
        private static void AssertBasicResponseMetadata(ChatResponse response)
        {
            Assert.IsNotNull(response.CreatedAt);
            Assert.IsNotNull(response.FinishReason);
            Assert.IsFalse(string.IsNullOrEmpty(response.ModelId));
            Assert.IsFalse(string.IsNullOrEmpty(response.ResponseId));
            Assert.IsNotNull(response.Usage?.InputTokenCount);
            Assert.IsNotNull(response.Usage?.OutputTokenCount);
            Assert.AreEqual(1, response.Messages.Count);

            foreach (AIContent content in response.Messages[0].Contents.Where(x => x is not TextContent && x is not TextReasoningContent))
            {
                Assert.IsNotNull(content.RawRepresentation);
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
}
