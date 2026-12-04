using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.AI;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class AnthropicStreamTestSupport
{
    internal const string PrematureEofMessage = "Anthropic message stream ended before receiving message_stop.";
    internal const string MessageStop = """{"type":"message_stop"}""";
    internal const string BlockStop = """{"type":"content_block_stop","index":0}""";

    internal const string MessageDelta = """
                                         {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":99}}
                                         """;

    internal const string SseError = """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""";
    private const string BlockStart = """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""";

    internal static readonly string MessageStart = $$$"""
                                                      {"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model",
                                                       "content":[],"stop_reason":null,"stop_sequence":null,"usage":{{{CanonicalStartUsage}}}}}
                                                      """;

    // Each stage ends at a different boundary without message_stop.
    internal static string IncompleteStream(int stage, string text = "partial") => stage switch
    {
        0 => "",
        1 => Sse("""{"type":"ping"}"""),
        2 => Sse(MessageStart),
        3 => TextPrefix(text),
        4 => TextPrefix(text) + Sse(BlockStop),
        5 => TextPrefix(text) + Sse(BlockStop, MessageDelta),
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    internal static string TextPrefix(string text = "partial") => Sse(MessageStart, BlockStart,
        $$$"""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":{{{JsonSerializer.Serialize(text)}}}}}""");

    internal static string CompleteStream(string text = "ok", bool withDelta = true)
        => TextPrefix(text) + Sse(BlockStop) + (withDelta ? Sse(MessageDelta) : "") + Sse(MessageStop);

    internal static string Sse(params string[] events) => string.Concat(events.Select(json =>
    {
        JsonElement value = JsonElement.Parse(json);
        return $"event: {value.GetProperty("type").GetString()}\ndata: {JsonSerializer.Serialize(value)}\n\n";
    }));

    internal static HttpResponseMessage StreamResponse(Stream body)
        => new(HttpStatusCode.OK) { Content = new TrackingSseContent(body) };

    internal static async Task Collect(IAsyncEnumerable<ChatResponseUpdate> stream, List<ChatResponseUpdate> updates)
    {
        await foreach (ChatResponseUpdate update in stream)
        {
            updates.Add(update);
        }
    }

    internal static void AssertPartialUpdates(List<ChatResponseUpdate> updates, string text)
    {
        Assert.AreEqual(text, string.Concat(updates.Select(update => update.Text)));
        foreach (ChatResponseUpdate update in updates)
        {
            Assert.IsNull(update.FinishReason);
            Assert.AreNotEqual(true, update.AdditionalProperties?.ContainsKey("anthropic.stop_reason"));
        }

        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<ErrorContent>());
    }

    internal static void AssertPrematureEof(SimulacrumChatException failure, IModelInfo model)
    {
        Assert.AreEqual(PrematureEofMessage, failure.Message);
        Assert.AreSame(model, failure.Model);
        Assert.AreEqual(Provider.Anthropic, failure.Provider);
        Assert.IsNull(failure.InnerException);
    }
}

internal sealed class TrackingSseContent : StreamContent
{
    internal TrackingSseContent(Stream body) : base(body)
        => this.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");

    internal bool Disposed { get; private set; }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.Disposed = true;
        }

        base.Dispose(disposing);
    }
}

internal sealed class ControlledAnthropicSseStream : Stream
{
    private readonly Channel<byte[]> chunks = Channel.CreateUnbounded<byte[]>();
    private Exception? failure;
    private ReadOnlyMemory<byte> remaining;
    internal TaskCompletionSource ReadPending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal OperationCanceledException? CancellationFailure { get; private set; }
    internal bool Disposed { get; private set; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (this.remaining.IsEmpty)
        {
            byte[]? chunk;
            while (!this.chunks.Reader.TryRead(out chunk))
            {
                this.ReadPending.TrySetResult();
                bool readable;
                try
                {
                    readable = await this.chunks.Reader.WaitToReadAsync(cancellationToken);
                }
                catch (OperationCanceledException error)
                {
                    this.CancellationFailure = error;
                    throw;
                }

                if (!readable)
                {
                    if (this.failure is not null)
                    {
                        throw this.failure;
                    }

                    return 0;
                }
            }

            this.remaining = chunk;
        }

        int count = Math.Min(buffer.Length, this.remaining.Length);
        this.remaining[..count].CopyTo(buffer);
        this.remaining = this.remaining[count..];
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.Disposed = true;
            this.Complete();
        }

        base.Dispose(disposing);
    }

    internal void Append(string sse) => this.chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(sse));
    internal void Complete() => this.chunks.Writer.TryComplete();

    internal void Fail(Exception error)
    {
        this.failure = error;
        this.Complete();
    }
}