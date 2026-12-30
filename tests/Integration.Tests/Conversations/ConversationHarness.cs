using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core.Utilities;
using Simulacrum.AI.Core.Extensions;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Integration.Tests.Conversations;

internal sealed class ConversationHarness : IAsyncDisposable
{
    public const string Folder = "/integration/trips/issaquah";
    private readonly string directory;
    private readonly bool journaling;
    private readonly ISummarizer? summarizer;
    private ServiceProvider provider;

    public ConversationHarness(Provider provider, string model, IChatClient client, bool journaling = false, bool naming = false)
    {
        this.Provider = provider;
        this.Model = model;
        this.Client = new RecordingChatClient(client);
        this.Tools = new ConversationTools(this.Client);
        this.journaling = journaling;
        if (naming)
        {
            ISummarizer supplied = this.Client.CreateSummarizer(new ChatOptions { MaxOutputTokens = 1024 });
            this.Summarizer = new RecordingSummarizer(supplied);
            this.summarizer = this.Summarizer;
        }

        this.directory = Path.Combine(Path.GetTempPath(), "simulacrum-conversation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.directory);
        this.Database = Path.Combine(this.directory, "conversation.db");
        this.provider = this.BuildProvider();
    }

    public Provider Provider { get; }
    public string Model { get; }
    public string Database { get; }
    public string TripCode { get; } = "TRIP826";
    public RecordingChatClient Client { get; }
    public ConversationTools Tools { get; }
    public RecordingSummarizer? Summarizer { get; }
    public IConversationStore Store => this.provider.GetRequiredService<IConversationStore>();
    public ToolExecutionJournal Journal => this.provider.GetRequiredService<ToolExecutionJournal>();

    public ChatMessage First => new(ChatRole.User, $"My trip code is {this.TripCode}. What is today's weather at my current location? Include the condition and temperature in degrees Celsius. Obtain the location and date from tools, and use the returned date unchanged for today's weather. " +
                                                   (this.Model.StartsWith("Llama-3", StringComparison.Ordinal) ? "Begin with a single get_location call with empty parameters, then wait for its result." : "First call get_location and get_datetime; do not call weather_info until both tools have returned results."));

    public ChatMessage Next => new(ChatRole.User, "What about tomorrow's weather at the same location? Include the condition and temperature in degrees Celsius.");
    public ChatMessage Recall => new(ChatRole.User, "What was my original trip code, and what were the two weather receipt_code values returned for today and tomorrow? Return all three codes exactly as stored in our conversation.");

    public async ValueTask DisposeAsync()
    {
        await this.provider.DisposeAsync();
        this.Client.Dispose();
        string resolved = Path.GetFullPath(this.directory);
        Assert.IsTrue(resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                      && Path.GetFileName(resolved).StartsWith("simulacrum-conversation-", StringComparison.Ordinal));
        Directory.Delete(resolved, recursive: true);
    }

    public static string Content(ChatMessage message)
    {
        JsonNode node = JsonNode.Parse(JsonSerializer.Serialize(message.Contents, AIJsonUtilities.DefaultOptions))!;
        Normalize(node);
        return message.Role + ":" + node.ToJsonString();
    }

    public static void AssertMessages(IReadOnlyList<ChatMessage> expected, IReadOnlyList<ChatMessage> actual, bool ids = true)
    {
        Assert.AreEqual(expected.Count, actual.Count, "Transcript length differs.");
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.AreEqual(Content(expected[i]), Content(actual[i]), $"Transcript differs at message {i}.");
            if (ids)
            {
                Assert.AreEqual(expected[i].MessageId, actual[i].MessageId, $"Message ID changed at {i}.");
            }
        }
    }

    public AsyncServiceScope Scope() => this.provider.CreateAsyncScope();
    public CancellationTokenSource Deadline() => new(TimeSpan.FromMinutes(this.Provider == Provider.LLama ? 10 : 2));

    public ChatOptions Options(bool tools = true) => new()
    {
        Instructions = !tools
            ? "Answer the user's question using the conversation history. Copy requested codes exactly. Do not invent information."
            : "Use get_location and get_datetime to obtain the user's location and current date before calling weather_info. " +
              "When either result is missing, your next response must request the missing get_location or get_datetime function with empty arguments. " +
              "For today's weather, use the date exactly as returned by get_datetime. For tomorrow's weather, add one calendar day to that date. Never guess weather, coordinates, dates, or tool results. " +
              "You may reuse previous location and datetime results for follow-up questions. " +
              "Call functions using the declared protocol exactly, with no Markdown, commentary, semicolon, or suffix. " +
              "Weather tool results are authoritative. Once weather_info returns weather for the requested date, do not call more tools; answer in plain text with that result's condition and temperature in degrees Celsius. Do not claim weather is unavailable. Keep all result fields available for later recall." +
              (this.Model.StartsWith("Llama-3", StringComparison.Ordinal) ? " This protocol accepts exactly one function call per assistant message. While facts are missing, return one JSON object for the next missing function and stop immediately. Wait for its result before selecting the next function. Never list a sequence of calls or use variable names as parameter values. After a weather result, output the answer as plain text instead of JSON." : "") +
              (this.Provider == Provider.DeepSeek ? " Weather latitude and longitude arguments must be JSON numbers, never quoted strings." : ""),
        Tools = tools ? this.Tools.Functions : null,
        ToolMode = tools ? ChatToolMode.Auto : ChatToolMode.None,
        Reasoning = this.Provider == Provider.LLama
            ? null
            : new ReasoningOptions
            {
                Effort = this.Provider == Provider.OpenRouter ? ReasoningEffort.Medium : ReasoningEffort.High,
                Output = ReasoningOutput.Full
            },
        Temperature = this.Provider == Provider.LLama ? 0 : null,
        Seed = this.Provider == Provider.LLama ? 42 : null,
        MaxOutputTokens = this.Provider == Provider.LLama ? 1024 : this.Provider is Provider.Anthropic or Provider.OpenRouter ? 4096 : null
    };

    public async Task ReopenAsync()
    {
        await this.provider.DisposeAsync();
        this.provider = this.BuildProvider();
    }

    public async Task<ConversationData> LoadAsync(Guid id)
    {
        ConversationData? data = await this.Store.GetConversationAsync(id);
        Assert.IsNotNull(data);
        return data;
    }

    public async Task AssertReopenedAsync(ConversationData before)
    {
        await this.ReopenAsync();
        ConversationData after = await this.LoadAsync(before.Id);
        Assert.AreEqual(before.Path, after.Path);
        Assert.AreEqual(before.CreatedAt, after.CreatedAt);
        Assert.AreEqual(before.UpdatedAt, after.UpdatedAt);
        Assert.AreEqual(before.Name, after.Name);
        AssertMessages(before.Messages, after.Messages);
    }

    public void AssertOutboundHistory(ConversationData previous, int requestIndex)
    {
        IReadOnlyList<ChatMessage> outbound = this.Client.Requests[requestIndex].Messages;
        HashSet<string?> priorIds = previous.Messages.Select(m => m.MessageId).ToHashSet();
        Assert.IsFalse(outbound.Where(m => priorIds.Contains(m.MessageId)).SelectMany(m => m.Contents).OfType<TextReasoningContent>().Any(),
            "Completed-turn reasoning was sent to the provider.");
        foreach (ChatMessage message in previous.Messages)
        {
            AIContent[] kept = message.Contents.Where(c => c is not TextReasoningContent).ToArray();
            if (kept.Length == 0)
            {
                continue;
            }

            ChatMessage? sent = outbound.SingleOrDefault(m => m.MessageId == message.MessageId);
            Assert.IsNotNull(sent, $"Prior message {message.MessageId} was missing from outbound history.");
            Assert.AreEqual(Content(new ChatMessage(message.Role, kept)), Content(sent), "Completed tool/text history changed during context building.");
        }
    }

    public async Task<IReadOnlyList<UsageRecord>> UsageAsync(Guid? id = null)
        => await this.Store.GetUsageAsync(new UsageQuery { ConversationId = id });

    public async Task AssertExchangeAsync(Guid id, IReadOnlyList<ChatMessage> baseline, IReadOnlyList<ChatMessage> expected,
        IReadOnlyList<ChatResponse> responses, IReadOnlyList<UsageRecord> priorUsage, bool grouped, bool journaled, Guid? turnId = null)
    {
        ConversationData stored = await this.LoadAsync(id);
        Assert.IsTrue(this.Tools.Invocations.All(i => i.Error is null),
            this.Tools.Invocations.FirstOrDefault(i => i.Error is not null)?.Error ?? "An executable fixture failed.");
        Assert.AreEqual(Folder, stored.Path);
        AssertMessages(baseline, stored.Messages.Take(baseline.Count).ToArray());
        ChatMessage[] appended = stored.Messages.Skip(baseline.Count).ToArray();
        AssertMessages(expected, appended, ids: false);
        Assert.IsTrue(stored.Messages.All(m => Guid.TryParse(m.MessageId, out Guid parsed) && parsed != Guid.Empty));
        Assert.AreEqual(stored.Messages.Count, stored.Messages.Select(m => m.MessageId).Distinct().Count());
        AssertTranscript(stored.Messages);
        Assert.AreEqual(ChatFinishReason.Stop, responses[^1].FinishReason, "Successful exchange must finish normally.");
        Assert.IsFalse(responses[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any());

        HashSet<Guid> previousIds = priorUsage.Select(u => u.Id).ToHashSet();
        UsageRecord[] usage = (await this.UsageAsync(id)).Where(u => !previousIds.Contains(u.Id)).ToArray();
        Assert.AreEqual(responses.Count, usage.Length, "Expected one usage row per actual response.");
        Assert.AreEqual(grouped ? 1 : responses.Count, usage.Select(u => u.TurnId).Distinct().Count());
        Assert.IsFalse(usage.Any(u => priorUsage.Any(p => p.TurnId == u.TurnId)), "A new exchange reused a previous turn identity.");
        if (turnId is not null)
        {
            Assert.IsTrue(usage.All(u => u.TurnId == turnId));
        }

        ChatClientMetadata metadata = (ChatClientMetadata)this.Client.GetService(typeof(ChatClientMetadata))!;
        ModelInfo? model = this.Client.GetService(typeof(ModelInfo)) as ModelInfo;
        Assert.AreEqual(this.Provider.ToString(), metadata.ProviderName, "The adapter's provider attribution differs from the selected provider.");
        Assert.IsTrue(string.Equals(this.Model, metadata.DefaultModelId,
            this.Provider == Provider.LLama ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal), "The adapter's model attribution differs from the selected model.");
        List<UsageRecord> unmatched = usage.ToList();
        foreach (ChatResponse response in responses)
        {
            Assert.IsNotNull(response.Usage, "The live provider returned no usage.");
            Assert.IsTrue(response.Usage.InputTokenCount > 0 && response.Usage.OutputTokenCount > 0);
            ChatMessage assistant = response.Messages.Last(m => m.Role == ChatRole.Assistant);
            UsageRecord? row = unmatched.FirstOrDefault(u => u.InputTokens == response.Usage.InputTokenCount && u.OutputTokens == response.Usage.OutputTokenCount &&
                                                             u.CachedInputTokens == response.Usage.CachedInputTokenCount && u.ReasoningTokens == response.Usage.ReasoningTokenCount &&
                                                             u.MessageId is not null && appended.Any(m => m.MessageId == u.MessageId.ToString() && Content(m) == Content(assistant)));
            Assert.IsNotNull(row, "Persisted usage/token fields or assistant message attribution differ from the actual response.");
            unmatched.Remove(row);
            Assert.AreEqual(metadata.ProviderName, row.Provider);
            Assert.AreEqual(model?.Publisher ?? ModelPublishers.Unknown, row.Publisher);
            Assert.AreEqual(response.ModelId ?? metadata.DefaultModelId, row.ModelId);
            Assert.AreEqual(row.ModelId, row.ModelName);
        }

        IReadOnlyList<ExecutionReviewRecord> completed = (await this.Journal.QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: id, Status: ExecutionTurnStatus.Completed, IncludeReviewed: true))).Records;
        ExecutionReviewRecord[] reviews = completed.Where(r => usage.Any(u => u.TurnId == r.TurnId)).ToArray();
        Assert.AreEqual(journaled ? 1 : 0, reviews.Length);
        if (!journaled)
        {
            return;
        }

        ExecutionReviewRecord review = (await this.Journal.GetReviewAsync(reviews.Single().TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Completed, review.Status);
        Assert.IsNotNull(review.CompletedAt);
        Assert.IsNull(review.InterruptionReason);
        Assert.AreEqual(ExecutionPersistenceMode.ConversationStore, review.PersistenceMode);
        AssertMessages(appended, review.Snapshots[^1].Messages);
        Assert.IsTrue(review.Snapshots.All(s => s.CaptureErrors.Count == 0));
        FunctionCallContent[] calls = appended.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToArray();
        Assert.AreEqual(calls.Length, review.Attempts.Count);
        for (int i = 0; i < calls.Length; i++)
        {
            FunctionCallContent call = calls[i];
            ToolExecutionReview attempt = review.Attempts[i];
            Assert.AreEqual(call.CallId, attempt.CallId);
            Assert.AreEqual(call.Name, attempt.ToolName);
            Assert.AreEqual(JsonSerializer.Serialize(call.Arguments), JsonSerializer.Serialize(attempt.Arguments));
            Assert.AreEqual(ToolObservation.Returned, attempt.Observation);
            Assert.IsTrue(attempt.ResultCaptured);
            FunctionResultContent result = appended.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single(r => r.CallId == call.CallId);
            Assert.AreEqual(JsonSerializer.Serialize(result.Result), JsonSerializer.Serialize(attempt.Result));
            Assert.IsTrue(responses[attempt.ModelRequestIndex].Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any(c => c.CallId == call.CallId));
        }
    }

    public async Task DiagnoseAsync(Exception error)
    {
        Console.WriteLine($"{this.Provider}/{this.Model}: {error}\nRequests: {this.Client.Requests.Count}");
        for (int i = 0; i < this.Client.Requests.Count; i++)
        {
            RecordingChatClient.Request request = this.Client.Requests[i];
            Console.WriteLine($"Request {i}, stream={request.Streaming}, finish={request.Response?.FinishReason}, usage={JsonSerializer.Serialize(request.Response?.Usage)}, partialUpdates={request.Updates.Count}, error={request.Error}");
            foreach (ChatMessage message in request.Messages)
            {
                Console.WriteLine("Outbound " + Content(message));
            }

            foreach (ChatMessage message in request.Response?.Messages ?? [])
            {
                Console.WriteLine("Response " + Content(message));
            }
        }

        Console.WriteLine("Tool trace: " + JsonSerializer.Serialize(this.Tools.Invocations));
        try
        {
            Console.WriteLine("Usage: " + JsonSerializer.Serialize(await this.UsageAsync()));
            foreach (ConversationMetadata data in await this.Store.GetConversationsAsync(new ConversationQuery()))
            foreach (ChatMessage message in (await this.LoadAsync(data.Id)).Messages)
            {
                Console.WriteLine("Persisted " + message.MessageId + " " + Content(message));
            }

            foreach (ExecutionTurnStatus status in Enum.GetValues<ExecutionTurnStatus>())
            foreach (ExecutionReviewRecord review in (await this.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: status, IncludeReviewed: true))).Records)
            {
                Console.WriteLine("Journal: " + JsonSerializer.Serialize(new
                {
                    review.TurnId, review.ConversationId, review.Status, review.InterruptionReason, review.InterruptionError,
                    review.ExecutionVersion, review.CompletedAt, review.Attempts,
                    snapshots = review.Snapshots.Select(s => new { s.Sequence, messages = s.Messages.Count, updates = s.PartialUpdates.Count, s.StreamCompleted, s.CaptureErrors })
                }));
            }
        }
        catch (Exception diagnosticError)
        {
            Console.WriteLine("Could not read database diagnostics: " + diagnosticError);
        }
    }

    private static void Normalize(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            // Journal capture initializes metadata dictionaries and stores SDK replay strings.
            // Neither changes the semantic content that crossed the provider boundary.
            obj.Remove("journal.raw_representation");
            foreach ((string key, JsonNode? value) in obj.ToArray())
            {
                if (value is not null)
                {
                    Normalize(value);
                }

                if (key.Equals("additionalProperties", StringComparison.OrdinalIgnoreCase) && value is JsonObject { Count: 0 })
                {
                    obj.Remove(key);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? child in array)
            {
                if (child is not null)
                {
                    Normalize(child);
                }
            }
        }
    }

    private static void AssertTranscript(IReadOnlyList<ChatMessage> messages)
    {
        Dictionary<string, string> unresolved = [];
        foreach (ChatMessage message in messages)
        {
            if (message.Role == ChatRole.User)
            {
                Assert.AreEqual(0, unresolved.Count, "A new user exchange began with unresolved calls.");
            }

            foreach (FunctionCallContent call in message.Contents.OfType<FunctionCallContent>())
            {
                Assert.AreEqual(ChatRole.Assistant, message.Role);
                Assert.IsFalse(string.IsNullOrWhiteSpace(call.CallId));
                AIFunctionDeclaration declaration = call.Name switch
                {
                    "get_location" => new Tools.LocationTool(),
                    "get_datetime" => new Tools.DateTimeTool(),
                    "weather_info" => new Tools.WeatherTool(),
                    _ => throw new AssertFailedException($"Unexpected function {call.Name}")
                };
                Assert.IsTrue(JsonUtil.IsValidAgainstSchema(declaration.JsonSchema, JsonUtil.ToJsonSchemaElement(call.Arguments)));
                Assert.IsTrue(unresolved.TryAdd(call.CallId, call.Name), "Duplicate unresolved call ID.");
            }

            foreach (FunctionResultContent result in message.Contents.OfType<FunctionResultContent>())
            {
                Assert.AreEqual(ChatRole.Tool, message.Role);
                Assert.IsTrue(unresolved.Remove(result.CallId), "Tool result has no preceding matching call.");
            }
        }

        Assert.AreEqual(0, unresolved.Count, "Successful transcript contains unresolved calls.");
        Assert.AreEqual(ChatRole.Assistant, messages[^1].Role);
    }

    private ServiceProvider BuildProvider()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSqliteConversations(options => options.ConnectionString = new SqliteConnectionStringBuilder
            { DataSource = this.Database, ForeignKeys = true, Pooling = false }.ToString());
        if (this.journaling)
        {
            services.AddToolExecutionJournaling();
        }

        if (this.summarizer is not null)
        {
            services.AddSingleton(this.summarizer);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    internal sealed class RecordingSummarizer(ISummarizer inner) : ISummarizer
    {
        public List<SummaryResponse<string>> Responses { get; } = [];

        public async Task<SummaryResponse<string>> GenerateConversationNameAsync(ChatMessage userMessage)
        {
            SummaryResponse<string> response = await inner.GenerateConversationNameAsync(userMessage);
            this.Responses.Add(response);
            return response;
        }
    }
}
