using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests
{
    /// <summary>
    /// Provides shared streaming response behavior tests for chat provider implementations.
    /// </summary>
    public abstract class GetStreamingResponseTestsBase
    {
        private readonly TestResources resources = new TestResources();
        private readonly Provider providerType;

        protected GetStreamingResponseTestsBase(Provider provider)
        {
            this.providerType = provider;
        }

        protected async Task Test_Ping_NullOptions(IModelInfo modelInfo)
        {
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Ping], options: null).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.IsTrue(response.Message.Contents.Count(x => x is TextContent) > 0);
            Assert.IsFalse(string.IsNullOrEmpty(response.Text));
            AssertUsagePopulated(response.Usage);
        }

        protected async Task Test_Prompt_OptionsDefault(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }

        protected async Task Test_Prompt_OptionsInstructions(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
                Instructions = "Always speak like you are a pirate."
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Archimedes], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }

        protected async Task Test_Prompt_OptionsSystemMessage(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            List<ChatMessage> input =
            [
                MessageBuilder.CreateSystemPrompt("Always speak like you are a pirate."),
                TestPrompt.Archimedes
            ];

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }

        /// <summary>
        /// Verifies that a multi-turn streaming conversation can be continued by replaying prior assistant responses.
        /// </summary>
        /// <param name="modelInfo">The model configuration to test.</param>
        /// <param name="reasoningEffort">The reasoning effort to request.</param>
        /// <param name="reasoningOutput">The reasoning output to request.</param>
        /// <returns>A task that represents the asynchronous test operation.</returns>
        protected async Task Test_Conversation_MultipleTurns(IModelInfo modelInfo, ReasoningEffort reasoningEffort, ReasoningOutput reasoningOutput)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions
                {
                    Effort = reasoningEffort,
                    Output = reasoningOutput
                }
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

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [prompt], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
            AssertFunctionCall(response.Message, webSearchTool);
            AssertUsagePopulated(response.Usage);
        }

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

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [prompt], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
            AssertFunctionCall(response.Message, locationTool);
            AssertUsagePopulated(response.Usage);
        }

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
                    AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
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

        protected async Task Test_LengthFinishReason(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                MaxOutputTokens = 16,
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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

        protected async Task Test_ResponseFormat_Json(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low },
                ResponseFormat = ChatResponseFormat.Json
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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

        protected async Task Test_ResponseFormat_JsonSchema(IModelInfo modelInfo)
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

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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

        protected async Task Test_UsageDetails_Mapped(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.Haiku], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
            AssertUsagePopulated(response.Usage);
        }

        protected async Task Test_ReasoningEffort_ModeBehavior(IModelInfo modelInfo)
        {
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            List<ChatMessage> input =
            [
                await MessageBuilder.CreateUserMessageAsync("Explain why the sky appears blue in two short sentences.")
            ];

            StreamingResponseSummary withoutReasoning = await AssertGetStreamingResponseAsync(
                client,
                input,
                new ChatOptions
                {
                    Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low }
                }).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, withoutReasoning.FinishReason);
            AssertMessageContentPresent(modelInfo, withoutReasoning.Message, ReasoningEffort.None);

            StreamingResponseSummary withReasoning = await AssertGetStreamingResponseAsync(
                client,
                input,
                new ChatOptions
                {
                    Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High }
                }).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, withReasoning.FinishReason);
            AssertMessageContentPresent(modelInfo, withReasoning.Message, ReasoningEffort.High);
        }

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
                await MessageBuilder.CreateUserMessageAsync("The special word is 'green'. Remember it. Answer with one short sentence explaining what this special word signify.")
            ];

            StreamingResponseSummary firstResponse = await AssertGetStreamingResponseAsync(client, firstInput, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, firstResponse.FinishReason);
            AssertMessageContentPresent(modelInfo, firstResponse.Message, reasoningEffort);

            List<ChatMessage> secondInput =
            [
                firstInput[0],
                firstResponse.Message,
                await MessageBuilder.CreateUserMessageAsync("What is the special word?")
            ];

            StreamingResponseSummary secondResponse = await AssertGetStreamingResponseAsync(client, secondInput, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, secondResponse.FinishReason);
            AssertMessageContentPresent(modelInfo, secondResponse.Message, reasoningEffort);
            StringAssert.Contains(secondResponse.Text, "green", StringComparison.OrdinalIgnoreCase);
        }

        protected async Task Test_DeveloperRole_Input(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low }
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            List<ChatMessage> input =
            [
                new ChatMessage(ChatRoles.Developer, [new TextContent("Answer in one short sentence and mention the word 'developer'.")]),
                await MessageBuilder.CreateUserMessageAsync("What role guided this response?")
            ];

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, input, options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Message, ReasoningEffort.None);
            StringAssert.Contains(response.Text, "developer", StringComparison.OrdinalIgnoreCase);
        }

        protected async Task Test_StopSequences(IModelInfo modelInfo)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low },
                StopSequences = ["<END>"]
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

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

        protected async Task Test_ImageContent(IModelInfo modelInfo, ReasoningEffort reasoningEffort)
        {
            ChatOptions options = new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = reasoningEffort },
            };

            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(this.providerType);
            using IChatClient client = provider.GetChatClient(modelInfo);

            ChatMessage message = await MessageBuilder.CreateUserMessageAsync("Describe this photo");
            message.Contents.Add(this.resources.JpegDataContent);

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [message], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
            AssertUsagePopulated(response.Usage);
            Assert.IsTrue(response.Text.Contains("macaw", StringComparison.OrdinalIgnoreCase) ||
                          response.Text.Contains("parrot", StringComparison.OrdinalIgnoreCase));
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

            StreamingResponseSummary response = await AssertGetStreamingResponseAsync(client, [TestPrompt.WebSearch], options).ConfigureAwait(false);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertMessageContentPresent(modelInfo, response.Message, reasoningEffort);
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
}
