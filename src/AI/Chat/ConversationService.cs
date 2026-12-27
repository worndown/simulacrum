using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Chat;

/// <summary>
/// Orchestrates conversation domain operations and persistence. Registered scoped. The caller
/// supplies the <c>IChatClient</c> per request; the service owns turn identity, usage recording,
/// and fire-and-forget auto-naming.
/// </summary>
public sealed partial class ConversationService : IConversationService, IDisposable
{
    private readonly IChatContextBuilder? contextBuilder;
    private readonly ConversationJournalDependencies journalDependencies;
    private readonly ILogger<ConversationService> logger;
    private readonly ConcurrentDictionary<Guid, byte> namingInProgress = new();
    private readonly Lock namingLock = new();
    private readonly List<Task> namingTasks = new();
    private readonly IServiceScopeFactory scopeFactory;

    private readonly CancellationTokenSource shutdownCts = new();
    private readonly IConversationStore store;
    private readonly ISummarizer? summarizer;
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// Creates the service over its store, time source, and optional summarizer/context builder.
    /// </summary>
    public ConversationService(
        IConversationStore store,
        TimeProvider timeProvider,
        IServiceScopeFactory scopeFactory,
        ILogger<ConversationService> logger,
        ISummarizer? summarizer = null,
        IChatContextBuilder? contextBuilder = null)
        : this(store, timeProvider, scopeFactory, logger, ConversationJournalDependencies.Disabled(timeProvider), summarizer, contextBuilder)
    {
    }

    /// <summary>
    /// Creates the service with explicit execution dependencies and a validated copy of journal options.
    /// </summary>
    internal ConversationService(
        IConversationStore store,
        TimeProvider timeProvider,
        IServiceScopeFactory scopeFactory,
        ILogger<ConversationService> logger,
        ConversationJournalDependencies journalDependencies,
        ISummarizer? summarizer = null,
        IChatContextBuilder? contextBuilder = null)
    {
        this.store = store;
        this.timeProvider = timeProvider;
        this.scopeFactory = scopeFactory;
        this.logger = logger;
        this.summarizer = summarizer;
        this.contextBuilder = contextBuilder;
        ToolExecutionJournalOptions options = journalDependencies.Options with { };
        options.Validate();
        this.journalDependencies = journalDependencies with { Options = options };
    }

    /// <summary>
    /// Occurs on a background thread after a conversation is automatically named.
    /// </summary>
    public event EventHandler<ConversationRenamedEventArgs>? ConversationRenamed;

    /// <summary>
    /// Runs and persists a turn for an existing conversation, records per-call usage and schedules
    /// auto-naming. Uses atomic history and journal completion when journaling is enabled.
    /// </summary>
    public async Task<IReadOnlyList<ChatResponse>> CompleteAsync(
        Guid conversationId,
        IChatClient client,
        ChatMessage userMessage,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (this.journalDependencies.Options.Enabled)
        {
            ConversationTurnCommitResult result = await this.CompleteJournaledAsync(
                new ConversationTurnRequest(conversationId, userMessage, options), client, cancellationToken).ConfigureAwait(false);
            return result.Responses;
        }

        Guid turnId = Guid.NewGuid();
        using TurnTelemetry telemetry = new(conversationId, turnId, client);
        try
        {
            ConversationData data = await this.store.GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false)
                                    ?? throw new KeyNotFoundException($"Conversation {conversationId} not found.");

            Conversation conversation = this.ToConversation(data, client);
            int loadedCount = conversation.Messages.Count;

            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(userMessage, options, cancellationToken).ConfigureAwait(false);

            await this.PersistTurnAsync(conversation, loadedCount, turnId, responses, telemetry, cancellationToken).ConfigureAwait(false);
            this.MaybeTriggerNaming(data, userMessage);
            return responses;
        }
        catch (Exception error)
        {
            telemetry.RecordFailure(error);
            throw;
        }
    }

    /// <summary>
    /// Streams a turn for an existing conversation, then persists its messages, records usage and
    /// schedules auto-naming after successful stream completion.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> CompleteStreamingAsync(
        Guid conversationId,
        IChatClient client,
        ChatMessage userMessage,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guid turnId = Guid.NewGuid();
        using TurnTelemetry telemetry = new(conversationId, turnId, client);
        IAsyncEnumerator<ChatResponseUpdate> stream = this.StreamTurnAsync(
            conversationId, turnId, client, userMessage, options, telemetry, cancellationToken).GetAsyncEnumerator();
        try
        {
            while (true)
            {
                // Each move resumes in the consumer's execution context.
                telemetry.MakeCurrent();
                try
                {
                    if (!await stream.MoveNextAsync().ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (Exception error)
                {
                    telemetry.RecordFailure(error);
                    throw;
                }

                yield return stream.Current;
            }
        }
        finally
        {
            telemetry.MakeCurrent();
            try
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                telemetry.RecordFailure(error);
                throw;
            }
        }
    }

    private async IAsyncEnumerable<ChatResponseUpdate> StreamTurnAsync(
        Guid conversationId, Guid turnId, IChatClient client, ChatMessage userMessage, ChatOptions? options,
        TurnTelemetry telemetry, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ConversationData data = await this.store.GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false)
                                ?? throw new KeyNotFoundException($"Conversation {conversationId} not found.");

        Conversation conversation = this.ToConversation(data, client);
        int loadedCount = conversation.Messages.Count;

        await foreach (ChatResponseUpdate update in conversation
                           .CompleteStreamingAsync(userMessage, options, cancellationToken)
                           .ConfigureAwait(false))
        {
            yield return update;
        }

        // Reached only on successful completion (a failed/cancelled stream throws out of the loop).
        await this.PersistTurnAsync(
                conversation, loadedCount, turnId, conversation.LastTurnResponses, telemetry, cancellationToken)
            .ConfigureAwait(false);

        this.MaybeTriggerNaming(data, userMessage);
    }

    /// <summary>
    /// Creates a conversation in the requested folder, optionally completing its first turn before
    /// persisting it, and returns the new conversation identifier.
    /// </summary>
    public async Task<Guid> CreateConversationAsync(
        IChatClient? client,
        ChatMessage? initialMessage,
        ChatOptions? options = null,
        string path = ConversationPath.Root,
        CancellationToken cancellationToken = default)
    {
        ConversationPath.Validate(path);

        if (initialMessage is null)
        {
            // Empty creation is atomic. No client needed.
            Conversation empty = new(NullChatClient.Instance, this.timeProvider, path);
            await this.store.CreateAsync(empty, cancellationToken).ConfigureAwait(false);
            return empty.Id;
        }

        if (client is null)
        {
            throw new ArgumentNullException(nameof(client), "A chat client is required when an initial message is provided.");
        }

        if (this.journalDependencies.Options.Enabled)
        {
            ConversationTurnCommitResult result = await this.CompleteJournaledAsync(
                new ConversationTurnRequest(null, initialMessage, options, path), client, cancellationToken).ConfigureAwait(false);
            return result.ConversationId;
        }

        Guid turnId = Guid.NewGuid();
        Conversation conversation = new(client, this.timeProvider, path) { ContextBuilder = this.contextBuilder };
        using TurnTelemetry telemetry = new(conversation.Id, turnId, client);
        try
        {
            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(initialMessage, options, cancellationToken).ConfigureAwait(false);

            EnsureMessageIds(conversation.Messages);
            await this.store.CreateAsync(conversation, cancellationToken).ConfigureAwait(false);
            telemetry.RecordHistoryCommit(responses.Count);
            await this.RecordTurnUsageAsync(conversation.Id, turnId, responses, client, cancellationToken).ConfigureAwait(false);

            if (this.summarizer is not null && conversation.Name is null)
            {
                this.TriggerAutoNaming(conversation.Id, initialMessage);
            }

            return conversation.Id;
        }
        catch (Exception error)
        {
            telemetry.RecordFailure(error);
            throw;
        }
    }

    /// <summary>
    /// Signals shutdown so in-flight auto-naming tasks observe cancellation, and disposes the
    /// shutdown token source.
    /// </summary>
    public void Dispose()
    {
        if (!this.shutdownCts.IsCancellationRequested)
        {
            this.shutdownCts.Cancel();
        }

        this.shutdownCts.Dispose();
    }

    /// <summary>
    /// Awaits any in-flight auto-naming tasks. Intended for tests.
    /// </summary>
    public async Task DrainNamingTasksAsync()
    {
        Task[] snapshot;
        lock (this.namingLock)
        {
            snapshot = this.namingTasks.ToArray();
        }

        if (snapshot.Length > 0)
        {
            await Task.WhenAll(snapshot).ConfigureAwait(false);
        }
    }

    private sealed class TurnTelemetry : IDisposable
    {
        private readonly Activity? activity;
        private bool historyCommitted;
        private string outcome = "abandoned";

        internal TurnTelemetry(Guid conversationId, Guid turnId, IChatClient client, string operationName = "Conversation.Turn")
        {
            this.activity = Telemetry.ActivitySource.StartActivity(operationName);
            if (this.activity is null)
            {
                return;
            }

            this.activity.SetTag(Telemetry.TagConversationId, conversationId);
            this.activity.SetTag(Telemetry.TagTurnId, turnId);
            try
            {
                (string provider, string? defaultModel) = GetClientInfo(client);
                this.activity.SetTag(Telemetry.TagProvider, provider);
                this.activity.SetTag(Telemetry.TagModelId, defaultModel);
            }
            catch (Exception)
            {
                // Client metadata is optional for tracing.
            }
        }

        internal void MakeCurrent()
        {
            if (this.activity is not null)
            {
                Activity.Current = this.activity;
            }
        }

        internal void RecordHistoryCommit(int responseCount)
        {
            this.historyCommitted = true;
            this.outcome = "completed";
            Telemetry.TurnsCompleted.Add(1);
            if (responseCount > 0)
            {
                Telemetry.ModelCalls.Add(responseCount);
            }
        }

        internal void RecordFailure(Exception error)
        {
            this.outcome = this.historyCommitted ? "post_commit_error"
                : error is OperationCanceledException ? "cancelled" : "failed";
        }

        public void Dispose()
        {
            this.activity?.SetTag("turn.outcome", this.outcome);
            this.activity?.SetStatus(this.outcome switch
            {
                "completed" => ActivityStatusCode.Ok,
                "failed" or "post_commit_error" => ActivityStatusCode.Error,
                _ => ActivityStatusCode.Unset
            });
            this.activity?.Dispose();
        }
    }

    /// <summary>
    /// Reads the provider name and default model ID from the client's metadata, with fallbacks.
    /// </summary>
    private static (string Provider, string? DefaultModel) GetClientInfo(IChatClient client)
    {
        ChatClientMetadata? metadata = client.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata;
        return (metadata?.ProviderName ?? "Unknown", metadata?.DefaultModelId);
    }

    /// <summary>
    /// Returns the GUID ID of the last assistant message in a response, or null when none has a
    /// parseable ID.
    /// </summary>
    private static Guid? ExtractAssistantMessageId(ChatResponse response)
    {
        for (int i = response.Messages.Count - 1; i >= 0; i--)
        {
            ChatMessage message = response.Messages[i];
            if (message.Role == ChatRole.Assistant && Guid.TryParse(message.MessageId, out Guid id))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>
    /// Assigns a fresh GUID ID to any message lacking a parseable one, so persisted messages and
    /// usage rows can reference them.
    /// </summary>
    private static void EnsureMessageIds(IEnumerable<ChatMessage> messages)
    {
        foreach (ChatMessage message in messages)
        {
            if (!Guid.TryParse(message.MessageId, out _))
            {
                message.MessageId = Guid.NewGuid().ToString();
            }
        }
    }

    /// <summary>
    /// Rehydrates a <see cref="Conversation"/> domain object from loaded data and the caller's client.
    /// </summary>
    private Conversation ToConversation(ConversationData data, IChatClient client)
        => new(
            data.Id, data.Name, data.Path, data.CreatedAt, data.UpdatedAt, data.IsFavorite, data.IsArchived,
            data.Messages, client, this.timeProvider)
        {
            ContextBuilder = this.contextBuilder
        };

    /// <summary>
    /// Persists the messages appended during a turn (those past <paramref name="loadedCount"/>) and
    /// records telemetry at the confirmed append, then records per-call usage.
    /// </summary>
    private async Task PersistTurnAsync(
        Conversation conversation,
        int loadedCount,
        Guid turnId,
        IReadOnlyList<ChatResponse> responses,
        TurnTelemetry telemetry,
        CancellationToken cancellationToken)
    {
        List<ChatMessage> newMessages = conversation.Messages.Skip(loadedCount).ToList();
        EnsureMessageIds(newMessages);
        await this.store.AppendMessagesAsync(conversation.Id, newMessages, loadedCount, cancellationToken).ConfigureAwait(false);
        telemetry.RecordHistoryCommit(responses.Count);
        await this.RecordTurnUsageAsync(conversation.Id, turnId, responses, conversation.ChatClient, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes one usage row per model response in the turn, all sharing <paramref name="turnId"/> and
    /// the resolved provider/model.
    /// </summary>
    private async Task RecordTurnUsageAsync(
        Guid conversationId,
        Guid turnId,
        IReadOnlyList<ChatResponse> responses,
        IChatClient client,
        CancellationToken cancellationToken)
    {
        foreach (UsageRecord record in this.PrepareTurnUsage(conversationId, turnId, responses, client))
        {
            await this.store.RecordUsageAsync(record, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Creates one usage record per response using the shared turn identity and client metadata.
    /// </summary>
    private UsageRecord[] PrepareTurnUsage(Guid conversationId, Guid turnId, IReadOnlyList<ChatResponse> responses, IChatClient client)
    {
        (string provider, string? defaultModel) = GetClientInfo(client);
        string publisher = (client.GetService(typeof(ModelInfo)) as ModelInfo)?.Publisher ?? ModelPublishers.Unknown;
        return responses.Select(response =>
        {
            string model = response.ModelId ?? defaultModel ?? string.Empty;
            return new UsageRecord
            {
                Id = Guid.NewGuid(),
                ConversationId = conversationId,
                TurnId = turnId,
                MessageId = ExtractAssistantMessageId(response),
                Provider = provider,
                Publisher = publisher,
                ModelId = model,
                ModelName = model,
                Timestamp = this.timeProvider.GetUtcNow(),
                InputTokens = (int?)response.Usage?.InputTokenCount,
                OutputTokens = (int?)response.Usage?.OutputTokenCount,
                CachedInputTokens = (int?)response.Usage?.CachedInputTokenCount,
                ReasoningTokens = (int?)response.Usage?.ReasoningTokenCount
            };
        }).ToArray();
    }

    /// <summary>
    /// Schedules background auto-naming when a summarizer is configured and the conversation is still
    /// unnamed, seeding it with the first user message.
    /// </summary>
    private void MaybeTriggerNaming(ConversationData data, ChatMessage userMessage)
    {
        if (this.summarizer is null || data.Name is not null)
        {
            return;
        }

        ChatMessage firstUserMessage = data.Messages.FirstOrDefault(m => m.Role == ChatRole.User) ?? userMessage;
        this.TriggerAutoNaming(data.Id, firstUserMessage);
    }

    /// <summary>
    /// Starts a background naming task for the conversation (deduplicated per conversation) and tracks
    /// it so it can be drained or cancelled on shutdown.
    /// </summary>
    private void TriggerAutoNaming(Guid conversationId, ChatMessage firstUserMessage)
    {
        if (!this.namingInProgress.TryAdd(conversationId, 0))
        {
            return; // Naming already in flight for this conversation.
        }

        Task task = Task.Run(() => this.GenerateNameAsync(conversationId, firstUserMessage, this.shutdownCts.Token));

        lock (this.namingLock)
        {
            this.namingTasks.Add(task);
        }

        _ = task.ContinueWith(
            completed =>
            {
                this.namingInProgress.TryRemove(conversationId, out _);
                lock (this.namingLock)
                {
                    this.namingTasks.Remove(completed);
                }
            },
            TaskScheduler.Default);
    }

    /// <summary>
    /// Generates and persists a conversation title via the summarizer on a background thread, records
    /// its usage, and raises <see cref="ConversationRenamed"/>. Skips the write if the conversation was
    /// renamed or deleted meanwhile; cancellation and failures are swallowed (logged).
    /// </summary>
    private async Task GenerateNameAsync(Guid conversationId, ChatMessage firstUserMessage, CancellationToken cancellationToken)
    {
        try
        {
            using Activity? activity = Telemetry.ActivitySource.StartActivity("Summarizer.GenerateName");
            activity?.SetTag(Telemetry.TagConversationId, conversationId);

            SummaryResponse<string> summary = await this.summarizer!.GenerateConversationNameAsync(firstUserMessage).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            await using AsyncServiceScope scope = this.scopeFactory.CreateAsyncScope();
            IConversationStore store = scope.ServiceProvider.GetRequiredService<IConversationStore>();

            ConversationMetadata? metadata = await store.GetConversationMetadataAsync(conversationId, cancellationToken).ConfigureAwait(false);
            if (metadata is null || metadata.Name is not null)
            {
                return;
            }

            await store.UpdateNameAsync(conversationId, summary.Response, metadata.UpdatedAt, cancellationToken).ConfigureAwait(false);

            ModelInfo? model = summary.ModelInfo;
            await store.RecordUsageAsync(
                new UsageRecord
                {
                    Id = Guid.NewGuid(),
                    ConversationId = conversationId,
                    TurnId = Guid.NewGuid(), // title generation is tracked on its own turn
                    MessageId = null,
                    Provider = summary.ClientMetadata?.ProviderName ?? "Unknown",
                    Publisher = model?.Publisher ?? ModelPublishers.Unknown,
                    ModelId = summary.ModelId ?? string.Empty,
                    ModelName = model?.Name ?? summary.ModelId ?? string.Empty,
                    Timestamp = this.timeProvider.GetUtcNow(),
                    InputTokens = (int?)summary.UsageDetails.InputTokenCount,
                    OutputTokens = (int?)summary.UsageDetails.OutputTokenCount,
                    CachedInputTokens = (int?)summary.UsageDetails.CachedInputTokenCount,
                    ReasoningTokens = (int?)summary.UsageDetails.ReasoningTokenCount
                },
                cancellationToken).ConfigureAwait(false);

            this.ConversationRenamed?.Invoke(this, new ConversationRenamedEventArgs(conversationId, summary.Response));
            this.logger.LogInformation("Auto-named conversation {ConversationId}.", conversationId);
        }
        catch (OperationCanceledException)
        {
            this.logger.LogInformation("Auto-naming cancelled for conversation {ConversationId}.", conversationId);
        }
        catch (Exception ex)
        {
            this.logger.LogWarning(ex, "Auto-naming failed for conversation {ConversationId}.", conversationId);
        }
    }
}
