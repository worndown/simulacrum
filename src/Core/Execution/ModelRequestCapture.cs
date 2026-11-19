using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

/// <summary>
/// Application-owned raw model capture. Assert stream success only after full enumeration and
/// provider disposal; partial updates never release tools. Dispose an unclosed capture to interrupt.
/// </summary>
public sealed class ModelRequestCapture : IAsyncDisposable
{
    private readonly JournaledTurnScope scope;
    private int operation;
    private bool streaming;
    private readonly StreamingFunctionCallAccumulator calls = new();
    internal bool IsClosed { get; private set; }
    internal ChatOptions? Options { get; }
    internal IReadOnlyList<FunctionCallContent> Calls => this.calls.Calls;

    internal ModelRequestCapture(JournaledTurnScope scope, int modelRequestIndex, IReadOnlyList<ChatMessage> requestMessages,
        ChatOptions? options)
    {
        this.scope = scope;
        this.ModelRequestIndex = modelRequestIndex;
        this.RequestMessages = requestMessages;
        this.Options = options;
    }

    public int ModelRequestIndex { get; }
    public IReadOnlyList<ChatMessage> RequestMessages { get; }

    public void AcceptResponse(ChatResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        this.Enter();
        try
        {
            if (this.streaming) throw new InvalidOperationException("Use CompleteStream after collecting streaming updates.");
            this.scope.AcceptResponse(this, response, false);
            this.IsClosed = true;
        }
        catch (Exception error) { this.scope.CaptureFailed(error, TurnInterruptionReason.ModelFailure); throw; }
        finally { this.Exit(); }
    }

    public void AddUpdate(ChatResponseUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        this.Enter();
        try
        {
            this.streaming = true;
            this.scope.AddUpdate(this, update);
            this.calls.Add(update);
        }
        catch (Exception error) { this.scope.CaptureFailed(error, TurnInterruptionReason.StreamFailure); throw; }
        finally { this.Exit(); }
    }

    public ChatResponse CompleteStream()
    {
        this.Enter();
        try
        {
            ChatResponse response = this.scope.AssembleStream(this);
            this.scope.AcceptResponse(this, response, true);
            this.IsClosed = true;
            return response;
        }
        catch (Exception error) { this.scope.CaptureFailed(error, TurnInterruptionReason.StreamFailure); throw; }
        finally { this.Exit(); }
    }

    public Task AbortAsync(Exception error, TurnInterruptionReason reason = TurnInterruptionReason.ModelFailure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        return this.CloseInterruptedAsync(error, reason);
    }

    public ValueTask DisposeAsync() => new(this.CloseInterruptedAsync(null,
        this.streaming ? TurnInterruptionReason.StreamDisposed : TurnInterruptionReason.Abandoned));

    private async Task CloseInterruptedAsync(Exception? error, TurnInterruptionReason reason)
    {
        if (this.IsClosed) return;
        this.Enter();
        try { await this.scope.AbortCaptureAsync(this, error, reason).ConfigureAwait(false); }
        finally { this.IsClosed = true; this.Exit(); }
    }

    private void Enter()
    {
        if (Interlocked.CompareExchange(ref this.operation, 1, 0) != 0)
            throw new InvalidOperationException("A model capture permits one operation at a time.");
        if (this.IsClosed) { this.Exit(); throw new InvalidOperationException("The model capture is already closed."); }
    }
    private void Exit() => Volatile.Write(ref this.operation, 0);
}
