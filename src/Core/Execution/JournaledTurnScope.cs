using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// One serial, explicit model/tool exchange. Failed or abandoned scopes retain review evidence and
/// cannot resume. Callers must finish a model continuation before completing a tool exchange.
/// </summary>
/// <remarks>
/// Model output is buffered until a tool boundary, interruption, or completion. A process crash can
/// lose output since the last boundary. Dispose only after an owned operation has unwound; concurrent
/// operations (including disposal) are rejected and disposal never cancels an in-flight tool.
/// </remarks>
public sealed class JournaledTurnScope : IToolExecutionContext, IAsyncDisposable
{
    private readonly List<ToolExecutionRecord> attempts = [];
    private readonly List<ToolCallReference> calls = [];
    private readonly IToolExecutor executor;
    private readonly List<ChatMessage> messages;
    private readonly ToolExecutionJournalOptions options;
    private readonly HashSet<ToolCallPosition> outstanding = [];
    private readonly List<ChatResponseUpdate> partialUpdates = [];
    private readonly Dictionary<int, ChatOptions?> requestOptions = [];
    private readonly List<int> responseOffsets = [];
    private readonly List<ChatResponse> responses = [];
    private readonly IToolExecutionJournalStore store;
    private readonly TimeProvider timeProvider;
    private ModelRequestCapture? capture;
    private CancellationTokenSource? cleanup;
    private bool disposed;
    private IReadOnlyList<ChatMessage> history;

    private IReadOnlyList<ChatMessage> initialEvidence = [];
    private int initialMessageCount;
    private TurnInterruption? interruption;
    private ToolCallReference? invocation;
    private ToolExecutionJournalException? journalFailure;
    private int nextRequestIndex;
    private int operation;
    private PreparedTurnCompletion? prepared;
    private bool preserveCommitEvidence;
    private ChatMessage? provisionalResult;
    private IReadOnlyList<ChatMessage> requestHistory;
    private bool streamCompleted;
    private ExecutionTurnRecord turn = null!;

    /// <summary>
    /// Initializes a turn scope with its journal, execution services, and copies of the starting messages.
    /// </summary>
    private JournaledTurnScope(ToolExecutionJournal journal, JournaledTurnStart start,
        IToolExecutor executor, TimeProvider timeProvider, ToolExecutionJournalOptions options)
    {
        this.store = journal.Store;
        this.executor = executor;
        this.timeProvider = timeProvider;
        this.options = options;
        this.Identity = start.Identity;
        this.PersistenceMode = start.PersistenceMode;
        this.history = LiveMessages(start.History);
        this.requestHistory = LiveMessages(start.RequestHistory ?? start.History);
        this.messages = LiveMessages(start.InitialMessages).ToList();
    }

    /// <summary>
    /// Gets the identifier of this execution turn.
    /// </summary>
    public Guid TurnId => this.Identity.TurnId;

    /// <summary>
    /// Gets the associated conversation identifier, if any.
    /// </summary>
    public Guid? ConversationId => this.Identity.ConversationId;

    /// <summary>
    /// Gets the identifier of the journal owner for this turn.
    /// </summary>
    public string OwnerId => this.Identity.OwnerId;

    /// <summary>
    /// Gets the persistence mode selected when the turn began.
    /// </summary>
    public ExecutionPersistenceMode PersistenceMode { get; }

    /// <summary>
    /// Gets the turn status, including an interruption observed before it is persisted.
    /// </summary>
    public ExecutionTurnStatus Status => this.interruption is not null ? ExecutionTurnStatus.Interrupted : this.turn.Status;

    /// <summary>
    /// Gets a copy of the current turn messages that retains live content and provider state.
    /// </summary>
    public IReadOnlyList<ChatMessage> Transcript => LiveMessages(this.messages);

    /// <summary>
    /// Gets copies of the accepted model responses that retain live content and provider state.
    /// </summary>
    public IReadOnlyList<ChatResponse> Responses => Array.AsReadOnly(this.responses.Select(LiveResponse).ToArray());

    /// <summary>
    /// Gets the collected tool call references that still require results.
    /// </summary>
    public IReadOnlyList<ToolCallReference> PendingToolCalls => Array.AsReadOnly(this.calls.Where(c => this.outstanding.Contains(c.Position)).ToArray());

    /// <summary>
    /// Gets whether a scope operation is currently in progress.
    /// </summary>
    public bool IsBusy => Volatile.Read(ref this.operation) != 0;

    /// <summary>
    /// Gets the turn, conversation, and owner identity used for journal writes.
    /// </summary>
    internal JournaledTurnIdentity Identity { get; }

    /// <summary>
    /// Gets the latest known journal version for concurrency checks.
    /// </summary>
    internal long JournalVersion => this.turn.Version;

    /// <summary>
    /// Gets a copy of the history supplied when this scope began.
    /// </summary>
    internal IReadOnlyList<ChatMessage> CompletedHistory => LiveMessages(this.history);

    /// <summary>
    /// Interrupts an abandoned active turn when appropriate and releases the scope's retained state.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (this.disposed)
        {
            return;
        }

        this.EnterOperation(allowTerminal: true, allowPrepared: true);
        try
        {
            if (this.turn.Status == ExecutionTurnStatus.Active && !this.preserveCommitEvidence)
            {
                await this.InterruptAsync(null, this.interruption?.Reason ?? TurnInterruptionReason.Abandoned).ConfigureAwait(false);
            }
        }
        finally
        {
            this.disposed = true;
            this.ReleaseCleanup();
            this.messages.Clear();
            this.responses.Clear();
            this.responseOffsets.Clear();
            this.calls.Clear();
            this.requestOptions.Clear();
            this.outstanding.Clear();
            this.attempts.Clear();
            this.partialUpdates.Clear();
            this.history = [];
            this.requestHistory = [];
            this.initialEvidence = [];
            this.provisionalResult = null;
            this.prepared = null;
            this.ExitOperation();
        }
    }

    /// <summary>
    /// Gets the journal identity used by the tool executor.
    /// </summary>
    JournaledTurnIdentity IToolExecutionContext.Identity => this.Identity;

    /// <summary>
    /// Gets the shared cleanup token, starting its timeout budget on the first request.
    /// </summary>
    CancellationToken IToolExecutionContext.GetCleanupToken(TimeSpan timeout, TimeProvider timeProvider)
        => (this.cleanup ??= new CancellationTokenSource(timeout, timeProvider)).Token;

    /// <summary>
    /// Persists the tool invocation checkpoint and retains the corresponding local attempt record.
    /// </summary>
    async Task<ToolInvocationCheckpoint> IToolExecutionContext.CheckpointInvocationAsync(FunctionCallContent call,
        ToolCallPosition position, CancellationToken cancellationToken)
    {
        ToolInvocationCheckpoint checkpoint = ToolInvocationCheckpoint.Create(this.Identity, position, call, this.Now());
        this.turn = await this.store.CheckpointInvocationAsync(this.Write(), checkpoint, cancellationToken).ConfigureAwait(false);
        this.attempts.Add(new ToolExecutionRecord(checkpoint.AttemptId, this.Identity, position, call.CallId, call.Name, checkpoint.Arguments,
            ToolDispatchState.Checkpointed, checkpoint.CheckpointedAt, checkpoint.CheckpointedAt, this.attempts.Count));
        return checkpoint;
    }

    /// <summary>
    /// Records a tool call that was not invoked and appends any resulting tool message after persistence succeeds.
    /// </summary>
    async Task IToolExecutionContext.RecordNotInvokedAsync(FunctionCallContent call, ToolCallPosition position,
        NotInvokedReason reason, FunctionResultContent? result, CancellationToken cancellationToken)
    {
        ToolInvocationOutcome outcome = new(Guid.NewGuid(), ToolObservation.NotInvoked, reason, null, this.Now(),
            result?.Result, result is not null);
        this.provisionalResult = result is null ? null : new ChatMessage(ChatRole.Tool, [result]);
        this.turn = await this.store.RecordNotInvokedAsync(this.Write(), call, position, outcome, cancellationToken).ConfigureAwait(false);
        this.attempts.Add(new ToolExecutionRecord(outcome.AttemptId, this.Identity, position, call.CallId, call.Name,
            call.Arguments is null ? null : new Dictionary<string, object?>(call.Arguments), ToolDispatchState.NotInvoked,
            null, outcome.ObservedAt, this.attempts.Count, outcome));
        this.AppendProvisional();
    }

    /// <summary>
    /// Persists a tool invocation outcome and appends any resulting tool message after persistence succeeds.
    /// </summary>
    async Task IToolExecutionContext.RecordOutcomeAsync(ToolInvocationOutcome outcome, FunctionResultContent? result,
        CancellationToken cancellationToken)
    {
        this.provisionalResult = result is null ? null : new ChatMessage(ChatRole.Tool, [result]);
        this.turn = await this.store.RecordOutcomeAsync(this.Write(), outcome, cancellationToken).ConfigureAwait(false);
        int index = this.attempts.FindIndex(a => a.AttemptId == outcome.AttemptId);
        this.attempts[index] = this.attempts[index] with { Outcome = outcome };
        this.AppendProvisional();
    }

    /// <summary>
    /// Begins and journals a raw or in-memory turn with the supplied messages and optional history.
    /// </summary>
    public static Task<JournaledTurnScope> BeginAsync(ToolExecutionJournal journal,
        IReadOnlyList<ChatMessage> initialMessages, IReadOnlyList<ChatMessage>? history = null,
        ExecutionPersistenceMode mode = ExecutionPersistenceMode.Raw, Guid? conversationId = null,
        Guid? turnId = null, ToolExecutionJournalOptions? journalOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        if (mode == ExecutionPersistenceMode.ConversationStore)
        {
            throw new NotSupportedException("Conversation-store turns require the atomic conversation adapter.");
        }

        ToolExecutionJournalOptions options = (journalOptions ?? journal.Options) with { };
        options.Validate();
        JournaledTurnStart start = new(new JournaledTurnIdentity(turnId ?? Guid.NewGuid(), conversationId, options.ResolveOwnerId()),
            mode, history ?? [], initialMessages);
        return BeginAsync(journal, start, new ToolExecutor(journal.TimeProvider, options), journal.TimeProvider, options, cancellationToken);
    }

    /// <summary>
    /// Begins an application-managed model capture after every outstanding tool call has been resolved.
    /// </summary>
    public ModelRequestCapture BeginModelRequest(ChatOptions? options = null)
    {
        this.EnterOperation();
        try
        {
            if (this.outstanding.Count != 0 || this.attempts.Any(a => a.Outcome is null))
            {
                throw new InvalidOperationException("Resolve every collected call before requesting a continuation.");
            }

            this.partialUpdates.Clear();
            this.streamCompleted = false;
            this.capture = new ModelRequestCapture(this, this.nextRequestIndex++, LiveMessages(this.requestHistory.Concat(this.messages)),
                ToolRequestOptions.Snapshot(options));
            return this.capture;
        }
        catch
        {
            this.ExitOperation();
            throw;
        }
    }

    /// <summary>
    /// Requests and accepts a model response, interrupting the turn if the request fails or is cancelled.
    /// </summary>
    public async Task<ChatResponse> GenerateResponseAsync(IChatClient client, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        await using ModelRequestCapture request = this.BeginModelRequest(options);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ChatResponse response = await client.GetResponseAsync(request.RequestMessages,
                ToolRequestOptions.Snapshot(request.Options), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            request.AcceptResponse(response);
            return response;
        }
        catch (Exception error)
        {
            await request.AbortAsync(error, error is OperationCanceledException
                ? TurnInterruptionReason.RequestCancellation
                : TurnInterruptionReason.ModelFailure).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Streams model updates and accepts the response only after successful exhaustion and provider disposal.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingResponseAsync(IChatClient client,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ModelRequestCapture request = this.BeginModelRequest(options);
        IAsyncEnumerator<ChatResponseUpdate>? enumerator = null;
        Exception? primary = null;
        bool exhausted = false;
        try
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                enumerator = client.GetStreamingResponseAsync(request.RequestMessages,
                    ToolRequestOptions.Snapshot(request.Options), cancellationToken).GetAsyncEnumerator(cancellationToken);
            }
            catch (Exception error)
            {
                primary = error;
                throw;
            }

            while (true)
            {
                ChatResponseUpdate update;
                try
                {
                    bool more = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!more)
                    {
                        exhausted = true;
                        break;
                    }

                    update = enumerator.Current;
                    request.AddUpdate(update);
                }
                catch (Exception error)
                {
                    primary = error;
                    throw;
                }

                yield return update;
            }
        }
        finally
        {
            Exception? finalError = null;
            try
            {
                if (enumerator is not null)
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                finalError = error;
            }

            if (exhausted && primary is null && finalError is null)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    request.CompleteStream();
                }
                catch (Exception error)
                {
                    finalError = error;
                }
            }

            try
            {
                if (!request.IsClosed)
                {
                    Exception error = primary ?? finalError ?? new InvalidOperationException("The stream was disposed before successful exhaustion.");
                    TurnInterruptionReason reason = error is OperationCanceledException ? TurnInterruptionReason.RequestCancellation
                        : primary is not null || finalError is not null ? TurnInterruptionReason.StreamFailure : TurnInterruptionReason.StreamDisposed;
                    await request.AbortAsync(error, reason).ConfigureAwait(false);
                }
            }
            finally
            {
                await request.DisposeAsync().ConfigureAwait(false);
            }

            if (primary is null && finalError is not null)
            {
                ExceptionDispatchInfo.Capture(finalError).Throw();
            }
        }
    }

    /// <summary>
    /// Invokes a tool call issued by the current completed response and records its journal evidence.
    /// </summary>
    public async Task<FunctionResultContent> InvokeToolAsync(ToolCallReference call, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        this.EnterOperation();
        try
        {
            if (call.TurnId != this.TurnId || !this.calls.Any(c => ReferenceEquals(c, call)) ||
                call.ModelRequestIndex != this.nextRequestIndex - 1)
            {
                throw new ArgumentException("Submit a call reference issued by this scope's current completed response.", nameof(call));
            }

            this.invocation = call;
            try
            {
                ChatOptions? selected = ToolRequestOptions.Snapshot(options ?? this.requestOptions[call.ModelRequestIndex]);
                return await this.executor.InvokeAsync(call.Call, selected, call.Position, this, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                TurnInterruptionReason reason = error is ToolExecutionJournalException ? TurnInterruptionReason.JournalFailure
                    : error is OperationCanceledException ? TurnInterruptionReason.ToolCancellation : TurnInterruptionReason.JournalFailure;
                await this.InterruptAsync(error, reason).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            this.invocation = null;
            this.ReleaseCleanup();
            this.ExitOperation();
        }
    }

    /// <summary>
    /// Completes a raw or in-memory turn after all tool results and a final model continuation have been accepted.
    /// </summary>
    public async Task CompleteAsync(CancellationToken cancellationToken = default)
    {
        if (this.PersistenceMode == ExecutionPersistenceMode.ConversationStore)
        {
            throw new NotSupportedException("Only the atomic conversation adapter can complete a store-backed turn.");
        }

        this.EnterOperation();
        try
        {
            this.ValidateComplete();
            try
            {
                ExecutionWrite write = this.Write();
                this.turn = await this.store.CompleteTurnAsync(write, true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                ToolExecutionJournalException failure = this.AsJournalFailure("CompleteTurn", error);
                await this.InterruptAsync(failure, TurnInterruptionReason.JournalFailure).ConfigureAwait(false);
                throw failure;
            }
        }
        finally
        {
            this.ReleaseCleanup();
            this.ExitOperation();
        }
    }

    /// <summary>
    /// Interrupts an active turn with the specified reason.
    /// </summary>
    public async Task AbortAsync(TurnInterruptionReason reason = TurnInterruptionReason.ExplicitAbort,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason));
        }

        this.EnterOperation(allowTerminal: true, allowPrepared: true);
        try
        {
            if (this.turn.Status == ExecutionTurnStatus.Active)
            {
                await this.InterruptAsync(null, reason).ConfigureAwait(false);
            }
        }
        finally
        {
            this.ReleaseCleanup();
            this.ExitOperation();
        }
    }

    /// <summary>
    /// Validates the starting messages and creates a journaled turn with the supplied execution services.
    /// </summary>
    internal static async Task<JournaledTurnScope> BeginAsync(ToolExecutionJournal journal, JournaledTurnStart start,
        IToolExecutor executor, TimeProvider timeProvider, ToolExecutionJournalOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        options = options with { };
        options.Validate();
        ValidateMessages(start.History);
        ValidateMessages(start.InitialMessages);
        if (start.RequestHistory is not null)
        {
            ValidateMessages(start.RequestHistory);
        }

        JournaledTurnScope scope = new(journal, start, executor, timeProvider, options);
        DateTimeOffset now = timeProvider.GetUtcNow();
        BeginExecutionTurn begin = new(start.Identity, start.PersistenceMode, start.BaseMessageCount,
            new TurnTranscriptSnapshot(1, 0, now, scope.messages, [], []), now);
        ExecutionJournalInvariants.ValidateBegin(begin);
        try
        {
            scope.turn = await journal.Store.BeginTurnAsync(begin, cancellationToken).ConfigureAwait(false);

            // The initial evidence is detached by the backend. Live requests keep runtime provider state.
            scope.initialEvidence = scope.turn.Snapshots[0].Messages;
            scope.initialMessageCount = scope.messages.Count;
            return scope;
        }
        catch (Exception error) when (error is not ArgumentException and not JournalInvalidTransitionException and not JournalConcurrencyConflictException)
        {
            throw scope.AsJournalFailure("BeginTurn", error);
        }
    }

    /// <summary>
    /// Freezes a complete conversation-store turn and captures detached evidence for an atomic commit.
    /// </summary>
    internal PreparedTurnCompletion PrepareCommit()
    {
        this.EnterOperation();
        try
        {
            if (this.PersistenceMode != ExecutionPersistenceMode.ConversationStore)
            {
                throw new NotSupportedException("Commit preparation requires conversation-store mode.");
            }

            this.ValidateComplete();

            // Assign once before detaching evidence; responses and the canonical buffer share IDs.
            foreach (ChatMessage message in this.messages)
            {
                if (!Guid.TryParse(message.MessageId, out Guid id) || id == Guid.Empty)
                {
                    message.MessageId = Guid.NewGuid().ToString("D");
                }
            }

            this.initialEvidence = LiveMessages(this.initialEvidence);
            for (int i = 0; i < this.initialMessageCount; i++)
            {
                this.initialEvidence[i].MessageId = this.messages[i].MessageId;
            }

            for (int r = 0; r < this.responses.Count; r++)
            {
                int offset = this.responseOffsets[r];
                foreach (ChatMessage message in this.responses[r].Messages)
                {
                    message.MessageId = this.messages[offset++].MessageId;
                }
            }

            JournalCapture<TurnTranscriptSnapshot> capture = JournalCodec.CaptureTranscript(this.Write().Snapshot);
            if (!capture.Captured)
            {
                ToolExecutionJournalException failure = this.AsJournalFailure("PrepareCommit", new InvalidOperationException(capture.Errors[0].Message));
                this.Latch(failure, TurnInterruptionReason.JournalFailure);
                throw failure;
            }

            return this.prepared = new PreparedTurnCompletion(this.Identity, this.JournalVersion, capture.Value!, capture.Value!.Messages,
                Array.AsReadOnly(this.responses.Select(LiveResponse).ToArray()), true);
        }
        finally
        {
            this.ExitOperation();
        }
    }

    // Manual callers may resolve outstanding calls after a rejected commit. Keep validation separate
    // from freezing/capture so an ordinary incomplete exchange does not trigger interruption cleanup.
    /// <summary>
    /// Checks whether the exchange can be committed without freezing it or capturing evidence.
    /// </summary>
    internal void ValidateCommitEligibility()
    {
        this.EnterOperation();
        try
        {
            this.ValidateComplete();
        }
        finally
        {
            this.ExitOperation();
        }
    }

    /// <summary>
    /// Validates and applies the authoritative completion record returned by an atomic conversation commit.
    /// </summary>
    internal void ApplyCommittedCompletion(ExecutionTurnRecord completedTurn)
    {
        ArgumentNullException.ThrowIfNull(completedTurn);
        this.EnterOperation(allowTerminal: true, allowPrepared: true);
        try
        {
            if (this.prepared is null || completedTurn.Identity != this.Identity ||
                completedTurn.PersistenceMode != ExecutionPersistenceMode.ConversationStore ||
                completedTurn.Status != ExecutionTurnStatus.Completed || completedTurn.Interruption is not null ||
                completedTurn.Version != checked(this.prepared.ExpectedJournalVersion + 1) ||
                completedTurn.CompletedAt is null || completedTurn.BaseMessageCount != this.turn.BaseMessageCount ||
                completedTurn.Snapshots[^1].Sequence != this.prepared.FinalSnapshot.Sequence)
            {
                throw new ArgumentException("The completion record must be the authoritative atomic commit for this prepared turn.", nameof(completedTurn));
            }

            this.turn = completedTurn;
            this.interruption = null;
            this.journalFailure = null;
            this.prepared = null;
        }
        finally
        {
            this.ExitOperation();
        }
    }

    /// <summary>
    /// Interrupts an active turn while retaining the supplied error diagnostic.
    /// </summary>
    internal async Task AbortWithErrorAsync(Exception error, TurnInterruptionReason reason)
    {
        this.EnterOperation(allowTerminal: true, allowPrepared: true);
        try
        {
            if (this.turn.Status == ExecutionTurnStatus.Active)
            {
                await this.InterruptAsync(error, reason).ConfigureAwait(false);
            }
        }
        finally
        {
            this.ReleaseCleanup();
            this.ExitOperation();
        }
    }

    // An uncertain commit is resolved by read-only review. Disposal must not mutate its evidence.
    /// <summary>
    /// Preserves evidence for an uncertain commit by preventing disposal from interrupting the turn.
    /// </summary>
    internal void PreserveCommitEvidence() => this.preserveCommitEvidence = true;

    /// <summary>
    /// Retains a copy of a streaming update after verifying that the capture owns the active scope operation.
    /// </summary>
    internal void AddUpdate(ModelRequestCapture request, ChatResponseUpdate update)
    {
        this.ValidateCapture(request);
        ChatResponseUpdate copy = update.Clone();
        copy.Contents = Array.AsReadOnly(update.Contents.ToArray());
        copy.AdditionalProperties = update.AdditionalProperties is null ? null : new AdditionalPropertiesDictionary(update.AdditionalProperties);
        this.partialUpdates.Add(copy);
    }

    /// <summary>
    /// Accepts a completed model response, collects its tool calls, and releases the model capture operation.
    /// </summary>
    internal void AcceptResponse(ModelRequestCapture request, ChatResponse response, bool streaming)
    {
        this.ValidateCapture(request);
        ValidateMessages(response.Messages);
        List<ToolCallReference> collected = [];
        int occurrence = 0;
        for (int m = 0; m < response.Messages.Count; m++)
        for (int c = 0; c < response.Messages[m].Contents.Count; c++)
        {
            if (response.Messages[m].Contents[c] is FunctionCallContent call)
            {
                collected.Add(new ToolCallReference(this.TurnId, new ToolCallPosition(request.ModelRequestIndex, m, c, occurrence++), call));
            }
        }

        this.responseOffsets.Add(this.messages.Count);
        this.messages.AddRange(LiveMessages(response.Messages));
        this.responses.Add(LiveResponse(response));
        this.calls.AddRange(collected);
        this.requestOptions.Add(request.ModelRequestIndex, request.Options);
        foreach (ToolCallReference call in collected)
        {
            this.outstanding.Add(call.Position);
        }

        this.streamCompleted = streaming;
        this.capture = null;
        this.ExitOperation();
    }

    /// <summary>
    /// Assembles buffered streaming updates into a response while verifying that every collected tool call survives.
    /// </summary>
    internal ChatResponse AssembleStream(ModelRequestCapture request)
    {
        this.ValidateCapture(request);
        if (this.partialUpdates.Any(u => u.Contents.Any(c => c is null)))
        {
            throw new ArgumentException("Observed stream content must not contain null entries.");
        }

        ChatResponse response = this.partialUpdates.ToChatResponseWithRawRepresentation();
        if (response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Count() != request.Calls.Count)
        {
            throw new InvalidOperationException("Stream assembly lost collected call occurrences.");
        }

        return response;
    }

    /// <summary>
    /// Interrupts the turn for a failed or abandoned model capture and releases its scope operation.
    /// </summary>
    internal async Task AbortCaptureAsync(ModelRequestCapture request, Exception? error, TurnInterruptionReason reason)
    {
        this.ValidateCapture(request, allowInterrupted: true);
        try
        {
            await this.InterruptAsync(error, reason).ConfigureAwait(false);
        }
        finally
        {
            this.capture = null;
            this.ReleaseCleanup();
            this.ExitOperation();
        }
    }

    /// <summary>
    /// Latches a model capture failure so the turn cannot continue.
    /// </summary>
    internal void CaptureFailed(Exception error, TurnInterruptionReason reason) => this.Latch(error, reason);

    /// <summary>
    /// Checks that the message collection, its messages, and their contents contain no null entries.
    /// </summary>
    private static void ValidateMessages(IEnumerable<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Any(m => m is null || m.Contents is null || m.Contents.Any(c => c is null)))
        {
            throw new ArgumentException("Messages and content must not contain null entries.", nameof(messages));
        }
    }

    /// <summary>
    /// Copies message containers and additional properties while retaining live content and provider representations.
    /// </summary>
    private static IReadOnlyList<ChatMessage> LiveMessages(IEnumerable<ChatMessage> messages)
        => Array.AsReadOnly(messages.Select(m =>
        {
            ChatMessage copy = m.Clone();
            copy.Contents = Array.AsReadOnly(m.Contents.ToArray());
            copy.AdditionalProperties = m.AdditionalProperties is null ? null : new AdditionalPropertiesDictionary(m.AdditionalProperties);
            return copy;
        }).ToArray());

    /// <summary>
    /// Copies a response's messages, usage, and additional properties while retaining live provider representations.
    /// </summary>
    private static ChatResponse LiveResponse(ChatResponse response)
    {
        UsageDetails? usage = null;
        if (response.Usage is not null)
        {
            usage = new UsageDetails();
            usage.Add(response.Usage);
        }

        return new ChatResponse(LiveMessages(response.Messages).ToList())
        {
            ResponseId = response.ResponseId, ConversationId = response.ConversationId, ModelId = response.ModelId,
            CreatedAt = response.CreatedAt, FinishReason = response.FinishReason, Usage = usage,
            ContinuationToken = response.ContinuationToken, RawRepresentation = response.RawRepresentation,
            AdditionalProperties = response.AdditionalProperties is null ? null : new AdditionalPropertiesDictionary(response.AdditionalProperties)
        };
    }

    /// <summary>
    /// Appends the provisional tool result and resolves its outstanding call after a successful journal write.
    /// </summary>
    private void AppendProvisional()
    {
        if (this.provisionalResult is null)
        {
            return;
        }

        this.messages.Add(this.provisionalResult);
        this.provisionalResult = null;
        this.outstanding.Remove(this.invocation!.Position);
    }

    /// <summary>
    /// Latches an interruption and persists the current evidence within the shared cleanup budget.
    /// </summary>
    private async Task InterruptAsync(Exception? error, TurnInterruptionReason reason)
    {
        this.Latch(error, reason);
        if (this.turn.Status != ExecutionTurnStatus.Active)
        {
            return;
        }

        CancellationToken token = default;
        try
        {
            token = ((IToolExecutionContext)this).GetCleanupToken(this.options.CleanupTimeout, this.timeProvider);
            token.ThrowIfCancellationRequested();
            this.turn = await this.store.InterruptTurnAsync(this.Write(), this.interruption!,
                this.journalFailure is null ? null : [JournalCodec.CaptureException(this.journalFailure.JournalError)], token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception cleanupError)
        {
            throw new ToolExecutionJournalException(this.Identity, this.journalFailure?.AttemptId,
                "InterruptTurn", token.IsCancellationRequested ? "CleanupTimeout" : "Cleanup",
                this.journalFailure is null ? cleanupError : new AggregateException(this.journalFailure, cleanupError),
                this.journalFailure?.InvocationMayHaveStarted == true,
                this.journalFailure?.ExecutionError ?? error,
                this.journalFailure?.Observation, this.journalFailure?.Result,
                (cleanupError as ToolExecutionJournalException)?.DurableTurn);
        }
    }

    /// <summary>
    /// Retains the first interruption and any authoritative journal failure evidence.
    /// </summary>
    private void Latch(Exception? error, TurnInterruptionReason reason)
    {
        if (error is ToolExecutionJournalException failure)
        {
            this.journalFailure ??= failure;
            if (failure.DurableTurn is { } durable && durable.Identity == this.Identity &&
                durable.PersistenceMode == this.PersistenceMode && durable.Version >= this.turn.Version)
            {
                this.turn = durable;
            }

            if (failure.Result is { } result && this.provisionalResult is null &&
                !this.messages.SelectMany(m => m.Contents).Any(c => ReferenceEquals(c, result)))
            {
                this.provisionalResult = new ChatMessage(ChatRole.Tool, [result]);
            }
        }

        this.interruption ??= new TurnInterruption(reason, this.Now(), error is null ? null : JournalCodec.CaptureException(error));
    }

    /// <summary>
    /// Returns an existing journal failure or wraps an error with this turn's identity and write context.
    /// </summary>
    private ToolExecutionJournalException AsJournalFailure(string operation, Exception error)
        => error as ToolExecutionJournalException ?? new ToolExecutionJournalException(this.Identity, null, operation, "Write", error, false,
            error as OperationCanceledException);

    /// <summary>
    /// Creates the next journal write with current transcript evidence, partial updates, and concurrency information.
    /// </summary>
    private ExecutionWrite Write()
    {
        DateTimeOffset now = this.Now();

        // Reuse detached initial evidence so mutating caller-owned initial messages cannot change it.
        IReadOnlyList<ChatMessage> evidence = Array.AsReadOnly(this.initialEvidence
            .Concat(this.messages.Skip(this.initialMessageCount))
            .Concat(this.provisionalResult is null ? [] : new[] { this.provisionalResult }).ToArray());
        return new ExecutionWrite(this.TurnId, this.OwnerId, this.turn.Version,
            new TurnTranscriptSnapshot(1, checked(this.turn.Snapshots[^1].Sequence + 1), now, evidence,
                this.partialUpdates.ToArray(), [], this.capture?.ModelRequestIndex, this.streamCompleted), now);
    }

    /// <summary>
    /// Gets the current time without moving backward from the latest persisted turn update.
    /// </summary>
    private DateTimeOffset Now()
    {
        DateTimeOffset now = this.timeProvider.GetUtcNow();
        return this.turn is not null && now < this.turn.UpdatedAt ? this.turn.UpdatedAt : now;
    }

    /// <summary>
    /// Checks that every tool call is resolved and a successful final model continuation permits completion.
    /// </summary>
    private void ValidateComplete()
    {
        if (this.capture is not null || this.invocation is not null || this.outstanding.Count != 0 ||
            this.attempts.Any(a => a.Outcome is null) || this.responses.Count == 0 ||
            this.responses[^1].Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any())
        {
            throw new InvalidOperationException("Completion requires every call result and a successful final model continuation.");
        }

        ExecutionJournalInvariants.ValidateExchangeComplete(this.turn, this.Write().Snapshot, true, this.attempts);
    }

    /// <summary>
    /// Checks that a capture still owns the scope operation and is permitted to use the current state.
    /// </summary>
    private void ValidateCapture(ModelRequestCapture request, bool allowInterrupted = false)
    {
        if (!ReferenceEquals(this.capture, request) || !this.IsBusy || this.disposed ||
            (!allowInterrupted && this.interruption is not null))
        {
            throw new InvalidOperationException("This model request no longer owns an active scope operation.");
        }
    }

    /// <summary>
    /// Acquires exclusive scope access and checks whether the current turn state permits the operation.
    /// </summary>
    private void EnterOperation(bool allowTerminal = false, bool allowPrepared = false)
    {
        if (Interlocked.CompareExchange(ref this.operation, 1, 0) != 0)
        {
            throw new InvalidOperationException("A turn scope permits only one operation at a time, including disposal.");
        }

        if (this.disposed || (!allowTerminal && (this.Status != ExecutionTurnStatus.Active || this.journalFailure is not null)) ||
            (!allowPrepared && this.prepared is not null))
        {
            this.ExitOperation();
            throw new InvalidOperationException("This scope is closed, interrupted, or frozen for commit; begin a new scope.");
        }
    }

    /// <summary>
    /// Releases exclusive scope access.
    /// </summary>
    private void ExitOperation() => Volatile.Write(ref this.operation, 0);

    /// <summary>
    /// Disposes and clears the shared cleanup timeout source.
    /// </summary>
    private void ReleaseCleanup()
    {
        this.cleanup?.Dispose();
        this.cleanup = null;
    }
}