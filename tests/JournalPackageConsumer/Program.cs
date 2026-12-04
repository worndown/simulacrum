using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite;
using Simulacrum.AI.Storage.Sqlite.Tests;

string path = Path.Combine(Path.GetTempPath(), $"sim-journal-consumer-{Guid.NewGuid():N}.db");
int effects = 0;
try
{
    await using ServiceProvider app = JournalGuideExamples.ConfigureJournal(path);
    SqliteConversationStore store = app.GetRequiredService<SqliteConversationStore>();
    ChatOptions options = new() { Tools = [new ConsumerFunction(() => { effects++; return "value"; })] };
    Guid id = await JournalGuideExamples.RunAutomaticAsync(app, new ConsumerClient(), options, default);
    using IServiceScope lifetime = app.CreateScope();
    await JournalGuideExamples.RunManualAsync(lifetime.ServiceProvider.GetRequiredService<IConversationService>(), id, new ConsumerClient(), options, default);
    Guid raw = await JournalGuideExamples.RunRawAsync(store.Journal, new ConsumerClient(), options, default);
    // Compile and execute the application-owned streaming capture example too.
    await using (JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [new(ChatRole.User, "question")]))
    {
        using ConsumerClient client = new();
        await JournalGuideExamples.CaptureRawStreamAsync(scope, client, options, default);
        foreach (ToolCallReference call in scope.PendingToolCalls) await scope.InvokeToolAsync(call);
        await scope.GenerateResponseAsync(client);
        await scope.CompleteAsync();
    }
    await JournalGuideExamples.ShowReviewsAsync(store.Journal, default);
    ExecutionReviewRecord acknowledged = await JournalGuideExamples.AcknowledgeAsync(store.Journal, raw, "consumer", default);
    if (!acknowledged.IsAcknowledgementCurrent) throw new InvalidOperationException("Acknowledgement was not current.");
    await JournalGuideExamples.PurgeTurnAsync(store.Journal, raw, default);
    await JournalGuideExamples.PurgeOrphansAsync(store.Journal, default);

    // A public custom history port and the original constructor remain usable with defaults disabled.
    IConversationStore custom = new PublicHistoryStore(store);
    ConversationService original = new(custom, TimeProvider.System, app.GetRequiredService<IServiceScopeFactory>(), NullLogger<ConversationService>.Instance);
    await original.CompleteAsync(id, new ConsumerClient(tools: false), new(ChatRole.User, "legacy"));
    IConversationService legacy = new LegacyService();
    await legacy.CompleteAsync(id, new ConsumerClient(), new(ChatRole.User, "legacy"));
    await foreach (ChatResponseUpdate _ in legacy.CompleteStreamingAsync(id, new ConsumerClient(), new(ChatRole.User, "legacy"))) { }
    try { await legacy.BeginTurnAsync(new(id, new(ChatRole.User, "unsupported")), new ConsumerClient()); throw new InvalidOperationException("Legacy service unexpectedly supports scopes."); }
    catch (NotSupportedException) { }
    if (effects != 4) throw new InvalidOperationException($"Expected four deliberate invocations, observed {effects}.");
    await MarkdownBackupAcceptance.RunAsync(custom, store, id);
    Console.WriteLine("Packed consumer: automatic, manual streaming, raw capture, review/purge and legacy APIs passed.");
}
finally
{
    SqliteConnection.ClearAllPools();
    foreach (string suffix in new[] { "", "-wal", "-shm" }) File.Delete(path + suffix);
}

sealed class ConsumerFunction(Func<object?> invoke) : AIFunction
{
    public override string Name => "echo";
    public override JsonElement JsonSchema => JsonSerializer.SerializeToElement(new { type = "object" });
    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => ValueTask.FromResult(invoke());
}

sealed class ConsumerClient(bool tools = true) : IChatClient
{
    private int requests;
    private ChatMessage Response() => this.requests++ == 0 && tools
        ? new(ChatRole.Assistant, [new FunctionCallContent("reused-id", "echo")]) : new(ChatRole.Assistant, "finished");
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => Task.FromResult(new ChatResponse(this.Response()));
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield return new() { Role = ChatRole.Assistant, Contents = this.Response().Contents };
    }
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;
    public void Dispose() { }
}

// Deliberately omits BeginTurnAsync: exercise its compatibility-preserving default interface member.
sealed class LegacyService : IConversationService
{
    public event EventHandler<ConversationRenamedEventArgs>? ConversationRenamed { add { } remove { } }
    public Task<IReadOnlyList<ChatResponse>> CompleteAsync(Guid conversationId, IChatClient client, ChatMessage userMessage,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ChatResponse>>([new(new ChatMessage(ChatRole.Assistant, "legacy"))]);
    public async IAsyncEnumerable<ChatResponseUpdate> CompleteStreamingAsync(Guid conversationId, IChatClient client, ChatMessage userMessage,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield return new(ChatRole.Assistant, "legacy stream");
    }
    public Task<Guid> CreateConversationAsync(IChatClient? client, ChatMessage? initialMessage, ChatOptions? options = null,
        string path = ConversationPath.Root, CancellationToken cancellationToken = default) => Task.FromResult(Guid.NewGuid());
}
