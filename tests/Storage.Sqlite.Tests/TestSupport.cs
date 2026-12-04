using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

/// <summary>
/// Base class for store tests: a frozen <see cref="FakeTimeProvider"/> for deterministic concurrency
/// tokens, helpers to spin up stores over fresh temp-file databases, and cleanup of those files.
/// </summary>
public abstract class SqliteStoreTestBase
{
    /// <summary>A client never invoked by store-level tests (conversations are seeded, not completed).</summary>
    protected static readonly IChatClient DummyClient = new StubChatClient();

    private readonly List<string> dbPaths = [];

    protected FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    [TestCleanup]
    public void CleanupDatabases()
    {
        foreach (string path in this.dbPaths)
        {
            TryDelete(path);
            TryDelete(path + "-wal");
            TryDelete(path + "-shm");
        }
    }

    protected static async Task AssertForeignKeysAsync(string databasePath)
    {
        await using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        Assert.IsFalse(await reader.ReadAsync(), "SQLite reported a foreign-key violation.");
    }

    /// <summary>Creates an initialized store over a brand-new temp database file.</summary>
    protected Task<SqliteConversationStore> CreateStoreAsync() => this.CreateStoreAsync(this.NewDbPath());

    /// <summary>Creates an initialized store over the given database path (reuse to reopen a file).</summary>
    protected Task<SqliteConversationStore> CreateStoreAsync(string path)
        => SqliteConversationStoreFactory.CreateAsync(path, this.Time);

    /// <summary>Reserves a unique temp database path, registered for cleanup.</summary>
    protected string NewDbPath()
    {
        string path = Path.Combine(Path.GetTempPath(), $"sim-sqlite-{Guid.NewGuid():N}.db");
        this.dbPaths.Add(path);
        return path;
    }

    /// <summary>Builds an unpersisted conversation with the given messages and flags.</summary>
    protected Conversation NewConversation(
        string? name = null,
        IEnumerable<ChatMessage>? messages = null,
        bool isFavorite = false,
        bool isArchived = false,
        string path = ConversationPath.Root)
    {
        DateTimeOffset now = this.Time.GetUtcNow();
        return new Conversation(
            Guid.NewGuid(), name, path, now, now, isFavorite, isArchived, messages ?? [], DummyClient, this.Time);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup; a lingering handle should not fail the test.
        }
    }
}

/// <summary>Message/response builders for the tests.</summary>
internal static class Build
{
    public static ChatMessage User(string text) => new(ChatRole.User, text);

    public static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    public static ChatMessage WithId(this ChatMessage message, Guid id)
    {
        message.MessageId = id.ToString();
        return message;
    }

    public static ChatResponse AssistantResponse(string text, UsageDetails? usage = null, string? modelId = null)
        => new(new ChatMessage(ChatRole.Assistant, text)) { Usage = usage, ModelId = modelId };
}

/// <summary>An <see cref="IChatClient"/> that throws if asked to complete — for seed-only tests.</summary>
internal sealed class StubChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>An <see cref="IChatClient"/> that returns queued responses in FIFO order.</summary>
internal sealed class FakeChatClient : IChatClient
{
    private readonly Queue<ChatResponse> responses = new();
    private readonly Queue<ChatResponseUpdate[]> streams = new();

    public List<ChatMessage[]> Calls { get; } = [];

    public Func<Task>? BeforeResponse { get; set; }

    public string? ProviderName { get; set; } = "TestProvider";

    public string? DefaultModelId { get; set; } = "test-model";

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        this.Calls.Add(messages.ToArray());
        if (this.BeforeResponse is not null)
        {
            await this.BeforeResponse();
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (this.responses.Count == 0)
        {
            throw new InvalidOperationException("FakeChatClient: no queued response.");
        }

        return this.responses.Dequeue();
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        this.Calls.Add(messages.ToArray());
        if (this.BeforeResponse is not null)
        {
            await this.BeforeResponse();
        }

        foreach (ChatResponseUpdate update in this.streams.Dequeue())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceType == typeof(ChatClientMetadata)
            ? new ChatClientMetadata(this.ProviderName, providerUri: null, this.DefaultModelId)
            : null;

    public void Dispose()
    {
    }

    public FakeChatClient RespondWith(ChatResponse response)
    {
        this.responses.Enqueue(response);
        return this;
    }

    public FakeChatClient StreamWith(params ChatResponseUpdate[] updates)
    {
        this.streams.Enqueue(updates);
        return this;
    }
}