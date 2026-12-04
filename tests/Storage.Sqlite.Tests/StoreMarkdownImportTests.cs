using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreMarkdownImportTests : SqliteStoreTestBase
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), $"sim-markdown-import-{Guid.NewGuid():N}");

    [TestCleanup]
    public void CleanupImports()
    {
        string resolved = Path.GetFullPath(this.workspace);
        Assert.AreEqual(Path.Combine(Path.GetTempPath(), Path.GetFileName(this.workspace)), resolved);
        if (Directory.Exists(resolved))
        {
            Directory.Delete(resolved, recursive: true);
        }
    }

    [TestMethod]
    public async Task ImportConversation_RoundTripsDurableDataAndRestoresIdentityAndPathAfterReopen()
    {
        using SqliteConversationStore source = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation("Original", path: "/Original/東京", isFavorite: true, isArchived: true,
            messages: [new ChatMessage(ChatRole.System, "System"),
                new ChatMessage(ChatRole.User, [new TextContent("searchable question"),
                    new DataContent(new byte[] { 0, 128, 255 }, "image/png") { Name = "image.png" }]),
                new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("Reason") { ProtectedData = "protected" },
                    new FunctionCallContent("correlation", "lookup", new Dictionary<string, object?> { ["opaque"] = new { value = 42 } })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("correlation", new { result = "opaque" })])
                {
                    AuthorName = "tool author",
                    AdditionalProperties = new AdditionalPropertiesDictionary { ["application.replay"] = new { payload = "opaque" } }
                }]);
        await source.CreateAsync(conversation);
        this.Time.Advance(TimeSpan.FromSeconds(2));
        await source.UpdateNameAsync(conversation.Id, "Changed", conversation.UpdatedAt);
        await source.RecordUsageAsync(new UsageRecord { ConversationId = conversation.Id, InputTokens = 7 });
        ConversationData expected = (await source.GetConversationAsync(conversation.Id))!;
        string filename = Path.Combine(this.NewDirectory(), "unrelated-name.md");
        await source.ExportConversationAsync(conversation.Id, filename);
        // The display is editable; the encoded payload remains authoritative.
        string markdown = await File.ReadAllTextAsync(filename);
        await File.WriteAllTextAsync(filename, "# Edited display\n\n" + markdown[markdown.LastIndexOf(ConversationMarkdownCodec.FooterPrefix, StringComparison.Ordinal)..]);

        string database = this.NewDbPath();
        using (SqliteConversationStore destination = await this.CreateStoreAsync(database))
        {
            Assert.AreEqual(conversation.Id, await destination.ImportConversationAsync(filename));
        }
        using SqliteConversationStore reopened = await this.CreateStoreAsync(database);
        AssertDataEqual(expected, (await reopened.GetConversationAsync(conversation.Id))!);
        CollectionAssert.AreEqual(new[] { "/Original", "/Original/東京" }, (await reopened.GetFoldersAsync(recursive: true)).ToArray());
        Assert.HasCount(1, await reopened.SearchAsync("searchable", new ConversationQuery { Filter = ConversationFilter.All }));
        Assert.HasCount(0, await reopened.GetUsageAsync(new UsageQuery()));
        await AssertForeignKeysAsync(database);
    }

    [TestMethod]
    public async Task ImportStore_UsesIndexIgnoresStaleFilesAndReusesFoldersIncludingIndexedEmptyFolders()
    {
        using SqliteConversationStore source = await this.CreateStoreAsync();
        Conversation first = this.NewConversation("Old", [Build.User("root message")]);
        Conversation archived = this.NewConversation("Archived", isArchived: true, path: "/Case/東京");
        await source.CreateAsync(first);
        await source.CreateAsync(archived);
        await source.CreateFolderAsync("/case/empty");
        string root = this.NewDirectory();
        await source.ExportStoreAsync(root, true, false);
        await source.UpdateNameAsync(first.Id, "New", first.UpdatedAt);
        await source.ExportStoreAsync(root, true, true); // Leaves an unlisted export with the same ID.
        await File.WriteAllTextAsync(Path.Combine(root, "unlisted.md"), "Not a Simulacrum export");
        // Physical empty directories are not required: the inventory restores the hierarchy.
        Directory.Delete(Directory.GetDirectories(root, "empty", SearchOption.AllDirectories).Single());
        using SqliteConversationStore destination = await this.CreateStoreAsync();
        await destination.CreateFolderAsync("/Case");
        Conversation existing = this.NewConversation("Existing", path: "/keep");
        await destination.CreateAsync(existing);

        await destination.ImportStoreAsync(root + Path.DirectorySeparatorChar);

        AssertDataEqual((await source.GetConversationAsync(first.Id))!, (await destination.GetConversationAsync(first.Id))!);
        AssertDataEqual((await source.GetConversationAsync(archived.Id))!, (await destination.GetConversationAsync(archived.Id))!);
        CollectionAssert.AreEqual(new[] { "/Case", "/Case/東京", "/case", "/case/empty", "/keep" },
            (await destination.GetFoldersAsync(recursive: true)).ToArray());
        Assert.HasCount(3, await destination.GetConversationsAsync(new ConversationQuery { Filter = ConversationFilter.All }));
    }

    [TestMethod]
    public async Task ImportStore_LooseFilesUseStableRelativePathOrderAndRestoreMetadataPaths()
    {
        string root = this.NewDirectory();
        ConversationData first = this.NewData("/metadata/first");
        ConversationData second = this.NewData("/metadata/second");
        await WriteConversationAsync(root, "z.md", second);
        await WriteConversationAsync(root, "nested/a.MD", first);
        await File.WriteAllTextAsync(Path.Combine(root, "ignored.txt"), "ignored");
        string database = this.NewDbPath();
        using SqliteConversationStore destination = await this.CreateStoreAsync(database);

        await destination.ImportStoreAsync(root);

        AssertDataEqual(first, (await destination.GetConversationAsync(first.Id))!);
        AssertDataEqual(second, (await destination.GetConversationAsync(second.Id))!);
        await using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM Conversations ORDER BY rowid";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        Assert.AreEqual(first.Id, reader.GetGuid(0));
        Assert.IsTrue(await reader.ReadAsync());
        Assert.AreEqual(second.Id, reader.GetGuid(0));
    }

    [TestMethod]
    public async Task ImportStore_EmptyLooseDirectoryIsNoOpAndFolderOnlyIndexRestoresAncestors()
    {
        using SqliteConversationStore destination = await this.CreateStoreAsync();
        string root = this.NewDirectory();
        await destination.ImportStoreAsync(root);
        Assert.HasCount(0, await destination.GetFoldersAsync(recursive: true));
        await WriteIndexAsync(root, new StoreMarkdownIndex(1, ["/empty/nested"], []));

        await destination.ImportStoreAsync(root);
        await destination.ImportStoreAsync(root);

        CollectionAssert.AreEqual(new[] { "/empty", "/empty/nested" }, (await destination.GetFoldersAsync(recursive: true)).ToArray());
    }

    [TestMethod]
    public async Task ImportStore_ChecksAndRestoresMoreThanOneBatchOfConversationAndMessageIds()
    {
        using SqliteConversationStore source = await this.CreateStoreAsync();
        List<Guid> ids = [];
        for (int i = 0; i < 105; i++)
        {
            Conversation conversation = this.NewConversation($"Title {i}", [Build.User($"searchable {i}")]);
            await source.CreateAsync(conversation);
            ids.Add(conversation.Id);
        }
        string root = this.NewDirectory();
        await source.ExportStoreAsync(root, true, false);
        using SqliteConversationStore destination = await this.CreateStoreAsync();

        await destination.ImportStoreAsync(root);

        CollectionAssert.AreEquivalent(ids, (await destination.GetConversationsAsync(new ConversationQuery { Limit = 200 })).Select(c => c.Id).ToList());
        Assert.HasCount(105, await destination.SearchAsync("searchable", new ConversationQuery { Limit = 200 }));
    }

    [TestMethod]
    public async Task ImportConversation_ConcurrentImportsSerializeDestinationIdentityChecks()
    {
        string root = this.NewDirectory();
        ConversationData data = this.NewData("/new/folder");
        await WriteConversationAsync(root, "conversation.md", data);
        string filename = Path.Combine(root, "conversation.md");
        string database = this.NewDbPath();
        WriteGate gate = new();
        ConnectionSignal connected = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(database, this.Time, gate);
        using SqliteConversationStore second = await StoreTransactionTestSupport.CreateAsync(database, this.Time, connected);

        (Exception? firstError, Exception? secondError) = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connected,
            () => first.ImportConversationAsync(filename), () => second.ImportConversationAsync(filename));

        Assert.IsNull(firstError);
        Assert.IsInstanceOfType<InvalidOperationException>(secondError);
        StringAssert.Contains(secondError.Message, data.Id.ToString());
        AssertDataEqual(data, (await second.GetConversationAsync(data.Id))!);
        Assert.HasCount(1, await second.GetConversationsAsync(new ConversationQuery()));
        await AssertForeignKeysAsync(database);
    }

    [TestMethod]
    [DataRow("malformed-conversation")]
    [DataRow("malformed-index")]
    [DataRow("checksum")]
    [DataRow("inventory-id")]
    [DataRow("conversation-path")]
    [DataRow("folder-path")]
    [DataRow("message-id")]
    public async Task ImportStore_ValidatesEntireInputBeforeAnyWrites(string failure)
    {
        string root = this.NewDirectory();
        ConversationData first = this.NewData("/would/create");
        ConversationData second = this.NewData("/second");
        StoreMarkdownIndex.ConversationEntry a = await WriteConversationAsync(root, "a.md", first);
        StoreMarkdownIndex.ConversationEntry b = await WriteConversationAsync(root, "z.md", second);
        switch (failure)
        {
            case "malformed-conversation":
                await File.WriteAllTextAsync(Path.Combine(root, "z.md"), "# Invalid export");
                break;
            case "malformed-index":
                await File.WriteAllTextAsync(Path.Combine(root, StoreMarkdownIndex.Filename), "# Invalid inventory");
                break;
            case "checksum":
                await WriteIndexAsync(root, new StoreMarkdownIndex(1, [], [a, b]));
                await File.AppendAllTextAsync(Path.Combine(root, "z.md"), "changed");
                break;
            case "inventory-id":
                await WriteIndexAsync(root, new StoreMarkdownIndex(1, [], [a, b with { Id = Guid.NewGuid() }]));
                break;
            case "conversation-path":
                await WriteConversationAsync(root, "z.md", second with { Path = "/invalid/../path" });
                break;
            case "folder-path":
                await WriteIndexAsync(root, new StoreMarkdownIndex(1, ["/invalid//folder"], [a, b]));
                break;
            case "message-id":
                second.Messages[0].MessageId = "provider-id";
                await WriteConversationAsync(root, "z.md", second);
                break;
        }
        WriteObserver observer = new();
        using SqliteConversationStore destination = await StoreTransactionTestSupport.CreateAsync(this.NewDbPath(), this.Time, observer);
        observer.Armed = true;

        await Assert.ThrowsExactlyAsync<FormatException>(() => destination.ImportStoreAsync(root));

        Assert.AreEqual(0, observer.Writes);
        Assert.HasCount(0, await destination.GetConversationsAsync(new ConversationQuery()));
        Assert.HasCount(0, await destination.GetFoldersAsync(recursive: true));
    }

    [TestMethod]
    [DataRow("conversation")]
    [DataRow("message-within-conversation")]
    [DataRow("message-across-conversations")]
    [DataRow("indexed-conversation")]
    [DataRow("destination-conversation")]
    [DataRow("destination-message")]
    public async Task ImportStore_RejectsDuplicateIdentitiesWithContextBeforeWrites(string duplicate)
    {
        string root = this.NewDirectory();
        ConversationData first = this.NewData("/new/first");
        ConversationData second = this.NewData("/new/second");
        Guid duplicateId = Guid.Parse(first.Messages[0].MessageId!);
        switch (duplicate)
        {
            case "conversation":
                second = second with { Id = first.Id };
                duplicateId = first.Id;
                break;
            case "message-within-conversation":
                first = first with { Messages = [first.Messages[0], Build.Assistant("duplicate").WithId(duplicateId)] };
                break;
            case "message-across-conversations":
                second.Messages[0].MessageId = duplicateId.ToString("N");
                break;
        }
        StoreMarkdownIndex.ConversationEntry a = await WriteConversationAsync(root, "a.md", first);
        StoreMarkdownIndex.ConversationEntry b = await WriteConversationAsync(root, "z.md", second);
        if (duplicate == "indexed-conversation")
        {
            await WriteIndexAsync(root, new StoreMarkdownIndex(1, [], [a, b with { Id = a.Id }]));
            duplicateId = a.Id;
        }
        WriteObserver observer = new();
        using SqliteConversationStore destination = await StoreTransactionTestSupport.CreateAsync(this.NewDbPath(), this.Time, observer);
        if (duplicate == "destination-conversation")
        {
            await destination.ImportConversationAsync(Path.Combine(root, "z.md"));
            duplicateId = second.Id;
        }
        else if (duplicate == "destination-message")
        {
            await destination.CreateAsync(this.NewConversation(messages: [Build.User("existing").WithId(duplicateId)]));
        }
        observer.Armed = true;

        InvalidOperationException exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => destination.ImportStoreAsync(root));

        StringAssert.Contains(exception.Message, duplicateId.ToString());
        StringAssert.Contains(exception.Message, ".md");
        Assert.AreEqual(0, observer.Writes);
        Assert.IsNull(await destination.GetConversationAsync(first.Id));
    }

    [TestMethod]
    [DataRow("../outside.md")]
    [DataRow("/absolute.md")]
    [DataRow("C:/outside.md")]
    [DataRow("folder/../../outside.md")]
    [DataRow("folder\\outside.md")]
    [DataRow("./inside.md")]
    [DataRow("folder//inside.md")]
    [DataRow("inside.md:stream")]
    [DataRow("folder. /inside.md")]
    public async Task ImportStore_RejectsUnsafeInventoryPaths(string filename)
    {
        string root = this.NewDirectory();
        await WriteIndexAsync(root, new StoreMarkdownIndex(1, [], [new(Guid.NewGuid(), filename, new string('0', 64))]));
        using SqliteConversationStore destination = await this.CreateStoreAsync();

        await Assert.ThrowsExactlyAsync<FormatException>(() => destination.ImportStoreAsync(root));

        Assert.HasCount(0, await destination.GetFoldersAsync(recursive: true));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ImportStore_RejectsNestedDirectoryLinks(bool indexed)
    {
        string root = this.NewDirectory();
        string outside = this.NewDirectory();
        StoreMarkdownIndex.ConversationEntry entry = await WriteConversationAsync(outside, "conversation.md", this.NewData("/linked"));
        string link = Path.Combine(root, "nested");
        await CreateDirectoryLinkAsync(link, outside);
        try
        {
            if (indexed)
            {
                await WriteIndexAsync(root, new StoreMarkdownIndex(1, [], [entry with { Filename = "nested/conversation.md" }]));
            }
            using SqliteConversationStore destination = await this.CreateStoreAsync();

            await Assert.ThrowsExactlyAsync<FormatException>(() => destination.ImportStoreAsync(root));

            Assert.IsNull(await destination.GetConversationAsync(entry.Id));
        }
        finally
        {
            Directory.Delete(link); // Delete the link itself, never its target.
        }
    }

    [TestMethod]
    [DataRow("conversation")]
    [DataRow("store")]
    public async Task Import_UnsupportedSchemaFailsWithoutMutatingTheStore(string kind)
    {
        string root = this.NewDirectory();
        string filename = Path.Combine(root, kind == "store" ? StoreMarkdownIndex.Filename : "conversation.md");
        string prefix = kind == "store" ? StoreMarkdownIndex.FooterPrefix : ConversationMarkdownCodec.FooterPrefix;
        await File.WriteAllTextAsync(filename, prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"version\":99}")) + " -->\n");
        using SqliteConversationStore destination = await this.CreateStoreAsync();

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => kind == "store"
            ? destination.ImportStoreAsync(root) : destination.ImportConversationAsync(filename));

        Assert.HasCount(0, await destination.GetConversationsAsync(new ConversationQuery()));
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"version\":1,\"folders\":[],\"conversations\":[{}]}")]
    [DataRow("{\"version\":1,\"folders\":null,\"conversations\":[]}")]
    [DataRow("{\"version\":1,\"folders\":[null],\"conversations\":[]}")]
    [DataRow("{\"version\":\"1\",\"folders\":[],\"conversations\":[]}")]
    public void StoreInventory_RejectsMalformedPayloads(string json)
        => Assert.ThrowsExactly<FormatException>(() => StoreMarkdownIndex.Decode(
            StoreMarkdownIndex.FooterPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) + " -->\n"));

    [TestMethod]
    public async Task ImportStore_MissingReferencedFileRetainsFilesystemException()
    {
        string root = this.NewDirectory();
        await WriteIndexAsync(root, new StoreMarkdownIndex(1, ["/would/create"], [new(Guid.NewGuid(), "missing.md", new string('0', 64))]));
        using SqliteConversationStore destination = await this.CreateStoreAsync();

        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => destination.ImportStoreAsync(root));

        Assert.HasCount(0, await destination.GetFoldersAsync(recursive: true));
    }

    [TestMethod]
    [DataRow("single", false)]
    [DataRow("directory", false)]
    [DataRow("directory", true)]
    [DataRow("folders", false)]
    public async Task Import_CancellationOrFailureAfterActualWritesRollsBackEveryTable(string kind, bool fail)
    {
        string root = this.NewDirectory();
        StoreMarkdownIndex.ConversationEntry a = await WriteConversationAsync(root, "a.md", this.NewData("/new/first"));
        StoreMarkdownIndex.ConversationEntry b = await WriteConversationAsync(root, "z.md", this.NewData("/new/second"));
        await WriteIndexAsync(root, new StoreMarkdownIndex(1, ["/empty/nested"], kind == "folders" ? [] : [a, b]));
        using CancellationTokenSource cancellation = new();
        InterruptAfterSave saved = new(cancellation, fail, kind == "directory" ? 2 : 1);
        InterruptAfterFolder folder = new(cancellation);
        string database = this.NewDbPath();
        using SqliteConversationStore destination = await StoreTransactionTestSupport.CreateAsync(database, this.Time, saved, folder);
        Conversation existing = this.NewConversation("retained", [Build.User("retained searchable")], path: "/retained");
        await destination.CreateAsync(existing);
        await destination.RecordUsageAsync(new UsageRecord { ConversationId = existing.Id, InputTokens = 5 });
        DateTimeOffset now = this.Time.GetUtcNow();
        await ((IToolExecutionJournalStore)destination).BeginTurnAsync(new BeginExecutionTurn(
            new JournaledTurnIdentity(Guid.NewGuid(), null, "retained-owner"), ExecutionPersistenceMode.Raw, null,
            new TurnTranscriptSnapshot(1, 0, now, [Build.User("retained execution evidence")], [], []), now));
        Dictionary<string, string> before = await ReadSnapshotAsync(database);
        saved.Armed = kind != "folders";
        folder.Armed = kind == "folders";

        Task Import() => kind == "single" ? destination.ImportConversationAsync(Path.Combine(root, "a.md"), cancellation.Token)
            : destination.ImportStoreAsync(root, cancellation.Token);
        if (fail)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(Import);
        }
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(Import);
        }

        Assert.IsTrue(saved.Interrupted || folder.Interrupted, "Interrupt only after actual writes inside the transaction.");
        Dictionary<string, string> after = await ReadSnapshotAsync(database);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], $"Import changed {table} despite rollback.");
        }
        using SqliteConversationStore reopened = await this.CreateStoreAsync(database);
        Assert.HasCount(1, await reopened.SearchAsync("retained", new ConversationQuery()));
        Assert.HasCount(0, await reopened.SearchAsync("imported", new ConversationQuery()));
        await AssertForeignKeysAsync(database);
    }

    private string NewDirectory()
    {
        string directory = Path.Combine(this.workspace, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private ConversationData NewData(string path)
        => new(Guid.NewGuid(), "Title", path, this.Time.GetUtcNow(), this.Time.GetUtcNow(), false, false,
            [Build.User("imported searchable text").WithId(Guid.NewGuid())]);

    private static void AssertDataEqual(ConversationData expected, ConversationData actual)
        => Assert.AreEqual(JsonSerializer.Serialize(expected, AIJsonUtilities.DefaultOptions), JsonSerializer.Serialize(actual, AIJsonUtilities.DefaultOptions));

    private static async Task<StoreMarkdownIndex.ConversationEntry> WriteConversationAsync(string root, string relativeFilename, ConversationData data)
    {
        string filename = Path.Combine(root, relativeFilename);
        Directory.CreateDirectory(Path.GetDirectoryName(filename)!);
        byte[] bytes = Encoding.UTF8.GetBytes(ConversationMarkdownCodec.Encode(data));
        await File.WriteAllBytesAsync(filename, bytes);
        return new(data.Id, relativeFilename, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static Task WriteIndexAsync(string root, StoreMarkdownIndex index)
        => File.WriteAllTextAsync(Path.Combine(root, StoreMarkdownIndex.Filename), index.Encode());

    private static async Task CreateDirectoryLinkAsync(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        // Junctions do not require Windows developer mode or symbolic-link privileges.
        ProcessStartInfo start = new("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "/c", "mklink", "/J", link, target })
        {
            start.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, await output + await error);
    }

    private static async Task<Dictionary<string, string>> ReadSnapshotAsync(string database)
    {
        await using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
        await connection.OpenAsync();
        Dictionary<string, string> result = [];
        foreach (string table in new[] { "Folders", "Conversations", "Messages", "ContentParts", "UsageRecords", "ConversationFts", "ExecutionTurns", "ToolExecutions" })
        {
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
            await using DbDataReader reader = await command.ExecuteReaderAsync();
            List<object[]> rows = [];
            while (await reader.ReadAsync())
            {
                object[] row = new object[reader.FieldCount];
                reader.GetValues(row);
                rows.Add(row);
            }
            result[table] = JsonSerializer.Serialize(rows);
        }
        return result;
    }

    private sealed class WriteObserver : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int Writes { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            this.Observe(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            this.Observe(command);
            return ValueTask.FromResult(result);
        }

        private void Observe(DbCommand command)
        {
            if (this.Armed && command.CommandText.StartsWith("INSERT", StringComparison.Ordinal))
            {
                this.Writes++;
            }
        }
    }

    private sealed class InterruptAfterSave(CancellationTokenSource cancellation, bool fail, int count) : SaveChangesInterceptor
    {
        public bool Armed { get; set; }
        public bool Interrupted { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (this.Armed && --count == 0)
            {
                this.Armed = false;
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(eventData.Context!.Database.CurrentTransaction);
                this.Interrupted = true;
                if (fail)
                {
                    throw new InvalidOperationException("Injected failure after actual import writes.");
                }
                cancellation.Cancel();
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class InterruptAfterFolder(CancellationTokenSource cancellation) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public bool Interrupted { get; private set; }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (this.Armed && command.CommandText.StartsWith("INSERT INTO Folders", StringComparison.Ordinal))
            {
                this.Armed = false;
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(command.Transaction);
                this.Interrupted = true;
                cancellation.Cancel();
            }
            return ValueTask.FromResult(result);
        }
    }
}
