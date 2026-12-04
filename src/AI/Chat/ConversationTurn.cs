using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat;

/// <summary>
/// Serial manual adapter; the shared scope owns capture, eligibility and invocation.
/// </summary>
internal sealed class ConversationTurn : IConversationTurn
{
    private readonly JournaledTurnScope scope;
    private IChatClient? client;
    private Func<CancellationToken, Task<ConversationTurnCommitResult>>? commit;
    private ConversationTurnCommitResult? committed;
    private ChatOptions? defaults;
    private bool disposed;
    private int operation;

    /// <summary>
    /// Creates a manual turn adapter over its journal scope, begin client, default options and commit callback.
    /// </summary>
    internal ConversationTurn(JournaledTurnScope scope, IChatClient client, ChatOptions? defaults,
        Func<CancellationToken, Task<ConversationTurnCommitResult>> commit)
    {
        this.scope = scope;
        this.client = client;
        this.defaults = defaults;
        this.commit = commit;
    }

    /// <summary>
    /// Gets the unique identifier of the journaled turn.
    /// </summary>
    public Guid TurnId => this.scope.TurnId;

    /// <summary>
    /// Gets the identifier of the conversation that will receive the committed turn.
    /// </summary>
    public Guid ConversationId => this.scope.ConversationId!.Value;

    /// <summary>
    /// Gets the journal owner identifier assigned when the turn began.
    /// </summary>
    public string OwnerId => this.scope.OwnerId;

    /// <summary>
    /// Gets the current execution status from the journal scope.
    /// </summary>
    public ExecutionTurnStatus Status => this.scope.Status;

    /// <summary>
    /// Gets the captured current-turn messages in order.
    /// </summary>
    public IReadOnlyList<ChatMessage> Transcript => this.scope.Transcript;

    /// <summary>
    /// Gets the assembled responses produced by the turn's model requests.
    /// </summary>
    public IReadOnlyList<ChatResponse> Responses => this.scope.Responses;

    /// <summary>
    /// Gets the captured tool calls that are currently eligible for explicit invocation.
    /// </summary>
    public IReadOnlyList<ToolCallReference> PendingToolCalls => this.scope.PendingToolCalls;

    /// <summary>
    /// Generates and journals a response using the begin client and default options when no options are supplied.
    /// </summary>
    public async Task<ChatResponse> GenerateResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        this.Enter();
        try
        {
            return await this.scope.GenerateResponseAsync(this.client!, options ?? this.defaults, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Streams and captures a model response, holding exclusive turn access until the stream is disposed.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingResponseAsync(ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        this.Enter();
        try
        {
            await foreach (ChatResponseUpdate update in this.scope.GenerateStreamingResponseAsync(this.client!, options ?? this.defaults, cancellationToken)
                               .ConfigureAwait(false))
            {
                yield return update;
            }
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Invokes and journals an eligible tool call, using its originating registration when options are null.
    /// </summary>
    public async Task<FunctionResultContent> InvokeToolAsync(ToolCallReference call, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        this.Enter();

        // Null selects the originating request's snapshotted registration in the shared scope.
        try
        {
            return await this.scope.InvokeToolAsync(call, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Atomically commits an eligible exchange to history and the journal, returning the cached result on subsequent calls.
    /// </summary>
    public async Task<ConversationTurnCommitResult> CommitAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref this.operation, 1, 0) != 0)
        {
            throw this.Incomplete();
        }

        try
        {
            if (this.committed is not null)
            {
                return this.committed;
            }

            if (this.disposed)
            {
                throw new ObjectDisposedException(nameof(IConversationTurn));
            }

            try
            {
                this.scope.ValidateCommitEligibility();
            }
            catch (InvalidOperationException) when (this.scope.Status == ExecutionTurnStatus.Active)
            {
                throw this.Incomplete();
            }

            return this.committed = await this.commit!(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Interrupts the turn with the supplied reason while retaining its journal evidence.
    /// </summary>
    public async Task AbortAsync(TurnInterruptionReason reason = TurnInterruptionReason.ExplicitAbort,
        CancellationToken cancellationToken = default)
    {
        this.Enter();
        try
        {
            await this.scope.AbortAsync(reason, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Disposes the journal scope and releases client references, interrupting an uncommitted active turn.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (this.disposed)
        {
            return;
        }

        this.Enter();
        try
        {
            await this.scope.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            this.disposed = true;
            this.client = null;
            this.defaults = null;
            this.commit = null;
            this.Exit();
        }
    }

    /// <summary>
    /// Creates an incomplete-turn exception containing the turn identity and captured responses.
    /// </summary>
    private JournaledTurnIncompleteException Incomplete()
        => new(this.TurnId, TurnInterruptionReason.OutstandingToolCalls, this.Responses);

    /// <summary>
    /// Acquires exclusive operation access and rejects concurrent operations or a disposed turn.
    /// </summary>
    private void Enter()
    {
        if (Interlocked.CompareExchange(ref this.operation, 1, 0) != 0)
        {
            throw new InvalidOperationException("A conversation turn permits only one operation at a time, including disposal.");
        }

        if (this.disposed)
        {
            this.Exit();
            throw new ObjectDisposedException(nameof(IConversationTurn));
        }
    }

    /// <summary>
    /// Releases exclusive operation access to the turn.
    /// </summary>
    private void Exit() => Volatile.Write(ref this.operation, 0);
}