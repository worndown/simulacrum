using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// Application-owned raw model capture. Assert stream success only after full enumeration and
/// provider disposal; partial updates never release tools. Dispose an unclosed capture to interrupt.
/// </summary>
public sealed class ModelRequestCapture : IAsyncDisposable
{
    private readonly StreamingFunctionCallAccumulator calls = new();
    private readonly JournaledTurnScope scope;
    private int operation;
    private bool streaming;

    /// <summary>
    /// Initializes a capture for a scope's model request, message snapshot, and options snapshot.
    /// </summary>
    internal ModelRequestCapture(JournaledTurnScope scope, int modelRequestIndex, IReadOnlyList<ChatMessage> requestMessages,
        ChatOptions? options)
    {
        this.scope = scope;
        this.ModelRequestIndex = modelRequestIndex;
        this.RequestMessages = requestMessages;
        this.Options = options;
    }

    /// <summary>
    /// Gets whether this capture has accepted a response or been interrupted.
    /// </summary>
    internal bool IsClosed { get; private set; }

    /// <summary>
    /// Gets the request options snapshot, retaining the live functions offered to this request.
    /// </summary>
    internal ChatOptions? Options { get; }

    /// <summary>
    /// Gets the original function call occurrences collected from streaming updates.
    /// </summary>
    internal IReadOnlyList<FunctionCallContent> Calls => this.calls.Calls;

    /// <summary>
    /// Gets the zero-based model request index within the turn.
    /// </summary>
    public int ModelRequestIndex { get; }

    /// <summary>
    /// Gets the message snapshot to send to the model for this request.
    /// </summary>
    public IReadOnlyList<ChatMessage> RequestMessages { get; }

    /// <summary>
    /// Interrupts an unclosed capture as an abandoned request or prematurely disposed stream.
    /// </summary>
    public ValueTask DisposeAsync() => new(this.CloseInterruptedAsync(null,
        this.streaming ? TurnInterruptionReason.StreamDisposed : TurnInterruptionReason.Abandoned));

    /// <summary>
    /// Accepts a non-streaming model response and closes the capture.
    /// </summary>
    public void AcceptResponse(ChatResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        this.Enter();
        try
        {
            if (this.streaming)
            {
                throw new InvalidOperationException("Use CompleteStream after collecting streaming updates.");
            }

            this.scope.AcceptResponse(this, response, false);
            this.IsClosed = true;
        }
        catch (Exception error)
        {
            this.scope.CaptureFailed(error, TurnInterruptionReason.ModelFailure);
            throw;
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Collects a streaming update without releasing its tool calls for execution.
    /// </summary>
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
        catch (Exception error)
        {
            this.scope.CaptureFailed(error, TurnInterruptionReason.StreamFailure);
            throw;
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Accepts the assembled response and closes the capture after the caller verifies successful stream exhaustion and provider disposal.
    /// </summary>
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
        catch (Exception error)
        {
            this.scope.CaptureFailed(error, TurnInterruptionReason.StreamFailure);
            throw;
        }
        finally
        {
            this.Exit();
        }
    }

    /// <summary>
    /// Interrupts an open capture and its turn with the supplied error and reason.
    /// </summary>
    public Task AbortAsync(Exception error, TurnInterruptionReason reason = TurnInterruptionReason.ModelFailure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason));
        }

        return this.CloseInterruptedAsync(error, reason);
    }

    /// <summary>
    /// Closes an open capture after recording its interruption through the owning scope.
    /// </summary>
    private async Task CloseInterruptedAsync(Exception? error, TurnInterruptionReason reason)
    {
        if (this.IsClosed)
        {
            return;
        }

        this.Enter();
        try
        {
            await this.scope.AbortCaptureAsync(this, error, reason).ConfigureAwait(false);
        }
        finally
        {
            this.IsClosed = true;
            this.Exit();
        }
    }

    /// <summary>
    /// Acquires exclusive capture access and rejects operations on a closed capture.
    /// </summary>
    private void Enter()
    {
        if (Interlocked.CompareExchange(ref this.operation, 1, 0) != 0)
        {
            throw new InvalidOperationException("A model capture permits one operation at a time.");
        }

        if (this.IsClosed)
        {
            this.Exit();
            throw new InvalidOperationException("The model capture is already closed.");
        }
    }

    /// <summary>
    /// Releases exclusive capture access.
    /// </summary>
    private void Exit() => Volatile.Write(ref this.operation, 0);
}