using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat;

/// <summary>Serial manual adapter; the shared scope owns capture, eligibility and invocation.</summary>
internal sealed class ConversationTurn : IConversationTurn
{
    private readonly JournaledTurnScope scope;
    private IChatClient? client;
    private ChatOptions? defaults;
    private Func<CancellationToken, Task<ConversationTurnCommitResult>>? commit;
    private int operation;
    private bool disposed;
    private ConversationTurnCommitResult? committed;

    internal ConversationTurn(JournaledTurnScope scope, IChatClient client, ChatOptions? defaults,
        Func<CancellationToken, Task<ConversationTurnCommitResult>> commit)
    {
        this.scope = scope;
        this.client = client;
        this.defaults = defaults;
        this.commit = commit;
    }

    public Guid TurnId => this.scope.TurnId;
    public Guid ConversationId => this.scope.ConversationId!.Value;
    public string OwnerId => this.scope.OwnerId;
    public ExecutionTurnStatus Status => this.scope.Status;
    public IReadOnlyList<ChatMessage> Transcript => this.scope.Transcript;
    public IReadOnlyList<ChatResponse> Responses => this.scope.Responses;
    public IReadOnlyList<ToolCallReference> PendingToolCalls => this.scope.PendingToolCalls;

    public async Task<ChatResponse> GenerateResponseAsync(ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        this.Enter();
        try { return await this.scope.GenerateResponseAsync(this.client!, options ?? this.defaults, cancellationToken).ConfigureAwait(false); }
        finally { this.Exit(); }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GenerateStreamingResponseAsync(ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        this.Enter();
        try
        {
            await foreach (ChatResponseUpdate update in this.scope.GenerateStreamingResponseAsync(this.client!, options ?? this.defaults, cancellationToken)
                .ConfigureAwait(false))
                yield return update;
        }
        finally { this.Exit(); }
    }

    public async Task<FunctionResultContent> InvokeToolAsync(ToolCallReference call, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        this.Enter();
        // Null selects the originating request's snapshotted registration in the shared scope.
        try { return await this.scope.InvokeToolAsync(call, options, cancellationToken).ConfigureAwait(false); }
        finally { this.Exit(); }
    }

    public async Task<ConversationTurnCommitResult> CommitAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref this.operation, 1, 0) != 0)
            throw this.Incomplete();
        try
        {
            if (this.committed is not null) return this.committed;
            if (this.disposed) throw new ObjectDisposedException(nameof(IConversationTurn));
            try { this.scope.ValidateCommitEligibility(); }
            catch (InvalidOperationException) when (this.scope.Status == ExecutionTurnStatus.Active)
            {
                throw this.Incomplete();
            }
            return this.committed = await this.commit!(cancellationToken).ConfigureAwait(false);
        }
        finally { this.Exit(); }
    }

    public async Task AbortAsync(TurnInterruptionReason reason = TurnInterruptionReason.ExplicitAbort,
        CancellationToken cancellationToken = default)
    {
        this.Enter();
        try { await this.scope.AbortAsync(reason, cancellationToken).ConfigureAwait(false); }
        finally { this.Exit(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (this.disposed) return;
        this.Enter();
        try { await this.scope.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            this.disposed = true;
            this.client = null;
            this.defaults = null;
            this.commit = null;
            this.Exit();
        }
    }

    private JournaledTurnIncompleteException Incomplete()
        => new(this.TurnId, TurnInterruptionReason.OutstandingToolCalls, this.Responses);

    private void Enter()
    {
        if (Interlocked.CompareExchange(ref this.operation, 1, 0) != 0)
            throw new InvalidOperationException("A conversation turn permits only one operation at a time, including disposal.");
        if (this.disposed)
        {
            this.Exit();
            throw new ObjectDisposedException(nameof(IConversationTurn));
        }
    }

    private void Exit() => Volatile.Write(ref this.operation, 0);
}
