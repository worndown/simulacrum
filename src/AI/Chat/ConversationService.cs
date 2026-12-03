using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Services;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Orchestrates conversation domain operations and persistence. Registered scoped. The caller
    /// supplies the <c>IChatClient</c> per request; the service owns turn identity, usage recording,
    /// and fire-and-forget auto-naming.
    /// </summary>
    public sealed partial class ConversationService : IConversationService, IDisposable
    {
        private readonly IConversationStore store;
        private readonly TimeProvider timeProvider;
        private readonly IServiceScopeFactory scopeFactory;
        private readonly ILogger<ConversationService> logger;
        private readonly ISummarizer? summarizer;
        private readonly IChatContextBuilder? contextBuilder;
        private readonly ConversationJournalDependencies journalDependencies;

        private readonly CancellationTokenSource shutdownCts = new();
        private readonly Lock namingLock = new();
        private readonly List<Task> namingTasks = new();
        private readonly ConcurrentDictionary<Guid, byte> namingInProgress = new();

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
            IConversationStore store, TimeProvider timeProvider, IServiceScopeFactory scopeFactory,
            ILogger<ConversationService> logger, ConversationJournalDependencies journalDependencies,
            ISummarizer? summarizer = null, IChatContextBuilder? contextBuilder = null)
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
                    new(conversationId, userMessage, options), client, cancellationToken).ConfigureAwait(false);
                return result.Responses;
            }
            Guid turnId = Guid.NewGuid();
            using Activity? activity = StartTurnActivity(conversationId, turnId, client);

            ConversationData data = await this.store.GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false)
                                    ?? throw new KeyNotFoundException($"Conversation {conversationId} not found.");

            Conversation conversation = this.ToConversation(data, client);
            int loadedCount = conversation.Messages.Count;

            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(userMessage, options, cancellationToken).ConfigureAwait(false);

            await this.PersistTurnAsync(conversationId, conversation, loadedCount, turnId, responses, client, cancellationToken)
                .ConfigureAwait(false);

            RecordTurnMetrics(responses.Count);
            this.MaybeTriggerNaming(data, userMessage);
            return responses;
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
            using Activity? activity = StartTurnActivity(conversationId, turnId, client);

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
                    conversationId, conversation, loadedCount, turnId, conversation.LastTurnResponses, client, cancellationToken)
                .ConfigureAwait(false);

            RecordTurnMetrics(conversation.LastTurnResponses.Count);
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
                Conversation empty = new Conversation(NullChatClient.Instance, this.timeProvider, path);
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
                    new(null, initialMessage, options, path), client, cancellationToken).ConfigureAwait(false);
                return result.ConversationId;
            }

            Guid turnId = Guid.NewGuid();
            Conversation conversation = new Conversation(client, this.timeProvider, path) { ContextBuilder = this.contextBuilder };

            // Run the first turn in memory. If it throws, nothing below runs — so nothing is persisted.
            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(initialMessage, options, cancellationToken).ConfigureAwait(false);

            EnsureMessageIds(conversation.Messages);
            await this.store.CreateAsync(conversation, cancellationToken).ConfigureAwait(false);
            await this.RecordTurnUsageAsync(conversation.Id, turnId, responses, client, cancellationToken).ConfigureAwait(false);

            if (this.summarizer is not null && conversation.Name is null)
            {
                this.TriggerAutoNaming(conversation.Id, initialMessage);
            }

            return conversation.Id;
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
        /// Rehydrates a <see cref="Conversation"/> domain object from loaded data and the caller's client.
        /// </summary>
        private Conversation ToConversation(ConversationData data, IChatClient client)
            => new(
                data.Id, data.Name, data.Path, data.CreatedAt, data.UpdatedAt, data.IsFavorite, data.IsArchived,
                data.Messages, client, this.timeProvider)
            {
                ContextBuilder = this.contextBuilder,
            };

        /// <summary>
        /// Persists the messages appended during a turn (those past <paramref name="loadedCount"/>) and
        /// records per-call usage. Skips the append when the turn produced no new messages.
        /// </summary>
        private async Task PersistTurnAsync(
            Guid conversationId,
            Conversation conversation,
            int loadedCount,
            Guid turnId,
            IReadOnlyList<ChatResponse> responses,
            IChatClient client,
            CancellationToken cancellationToken)
        {
            List<ChatMessage> newMessages = conversation.Messages.Skip(loadedCount).ToList();
            if (newMessages.Count > 0)
            {
                EnsureMessageIds(newMessages);
                await this.store.AppendMessagesAsync(conversationId, newMessages, loadedCount, cancellationToken).ConfigureAwait(false);
            }

            await this.RecordTurnUsageAsync(conversationId, turnId, responses, client, cancellationToken).ConfigureAwait(false);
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
                await this.store.RecordUsageAsync(record, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Creates one usage record per response using the shared turn identity and client metadata.
        /// </summary>
        private UsageRecord[] PrepareTurnUsage(Guid conversationId, Guid turnId, IReadOnlyList<ChatResponse> responses, IChatClient client)
        {
            (string provider, string? defaultModel) = GetClientInfo(client);
            string publisher = (client.GetService(typeof(IModelInfo)) as IModelInfo)?.Publisher ?? ModelPublishers.Unknown;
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
                        ReasoningTokens = (int?)response.Usage?.ReasoningTokenCount,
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

                IModelInfo model = summary.ModelInfo;
                await store.RecordUsageAsync(
                    new UsageRecord
                    {
                        Id = Guid.NewGuid(),
                        ConversationId = conversationId,
                        TurnId = Guid.NewGuid(), // title generation is tracked on its own turn
                        MessageId = null,
                        Provider = summary.ClientMetadata?.ProviderName ?? "Unknown",
                        Publisher = model.Publisher,
                        ModelId = model.Id,
                        ModelName = model.Name,
                        Timestamp = this.timeProvider.GetUtcNow(),
                        InputTokens = (int?)summary.UsageDetails.InputTokenCount,
                        OutputTokens = (int?)summary.UsageDetails.OutputTokenCount,
                        CachedInputTokens = (int?)summary.UsageDetails.CachedInputTokenCount,
                        ReasoningTokens = (int?)summary.UsageDetails.ReasoningTokenCount,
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

        /// <summary>
        /// Starts the turn-level telemetry span, tagging it with conversation, turn, and client info.
        /// </summary>
        private static Activity? StartTurnActivity(Guid conversationId, Guid turnId, IChatClient client)
        {
            Activity? activity = Telemetry.ActivitySource.StartActivity("Conversation.Turn");
            if (activity is not null)
            {
                (string provider, string? defaultModel) = GetClientInfo(client);
                activity.SetTag(Telemetry.TagConversationId, conversationId);
                activity.SetTag(Telemetry.TagTurnId, turnId);
                activity.SetTag(Telemetry.TagProvider, provider);
                activity.SetTag(Telemetry.TagModelId, defaultModel);
            }

            return activity;
        }

        /// <summary>
        /// Increments the turns-completed and model-calls counters for a completed turn.
        /// </summary>
        private static void RecordTurnMetrics(int modelCalls)
        {
            Telemetry.TurnsCompleted.Add(1);
            if (modelCalls > 0)
            {
                Telemetry.ModelCalls.Add(modelCalls);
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
    }
}
