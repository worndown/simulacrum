using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;

namespace Simulacrum.AI.Integration.Tests.Conversations;

/// <summary>Observes the adapter without adding tool execution or changing its service metadata.</summary>
internal sealed class RecordingChatClient(IChatClient inner) : IChatClient
{
    public List<Request> Requests { get; } = [];
    public IEnumerable<ChatResponse> Responses => this.Requests.Where(r => r.Response is not null).Select(r => r.Response!);

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ChatMessage[] input = messages.ToArray();
        Request request = this.Record(input, false);
        try
        {
            ChatResponse response = await inner.GetResponseAsync(input, options, cancellationToken);
            request.Response = response;
            return response;
        }
        catch (Exception error)
        {
            request.Error = Describe(error);
            throw;
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatMessage[] input = messages.ToArray();
        Request request = this.Record(input, true);
        IAsyncEnumerator<ChatResponseUpdate> stream;
        try
        {
            stream = inner.GetStreamingResponseAsync(input, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception error)
        {
            request.Error = Describe(error);
            throw;
        }

        try
        {
            while (true)
            {
                bool moved;
                try
                {
                    moved = await stream.MoveNextAsync();
                }
                catch (Exception error)
                {
                    request.Error = Describe(error);
                    throw;
                }

                if (!moved)
                {
                    break;
                }

                request.Updates.Add(stream.Current);
                yield return stream.Current;
            }
        }
        finally
        {
            try
            {
                await stream.DisposeAsync();
            }
            catch (Exception error)
            {
                request.Error = Describe(error);
                throw;
            }
        }

        request.Response = request.Updates.ToChatResponseWithRawRepresentation();
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);
    public void Dispose() => inner.Dispose();

    private static string Describe(Exception error)
        => error + (error.Data["llama.raw_response"] is string raw ? "\nRejected native response: " + raw : "");

    private Request Record(ChatMessage[] input, bool streaming)
    {
        // Copy polymorphic content at dispatch time: subsequent service-assigned IDs must not
        // change the recorded outbound history. Raw SDK objects are deliberately excluded.
        Request request = new(input.Select(m => new ChatMessage(m.Role,
                JsonSerializer.Deserialize<List<AIContent>>(JsonSerializer.Serialize(m.Contents, AIJsonUtilities.DefaultOptions), AIJsonUtilities.DefaultOptions)!)
            { MessageId = m.MessageId, AuthorName = m.AuthorName }).ToArray(), streaming);
        this.Requests.Add(request);
        return request;
    }

    internal sealed record Request(IReadOnlyList<ChatMessage> Messages, bool Streaming)
    {
        public List<ChatResponseUpdate> Updates { get; } = [];
        public ChatResponse? Response { get; set; }
        public string? Error { get; set; }
    }
}