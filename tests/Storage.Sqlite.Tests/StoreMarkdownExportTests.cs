using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreMarkdownExportTests : SqliteStoreTestBase
{
    private readonly List<string> exportDirectories = [];

    [TestCleanup]
    public void CleanupExports()
    {
        foreach (string directory in this.exportDirectories.Where(Directory.Exists))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task ExportStore_EmptyStoreHasIndexAndEmptyFolderHierarchy()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        await store.CreateFolderAsync("/empty/nested");
        string destination = this.NewExportDirectory();

        await store.ExportStoreAsync(destination, false, false);

        StoreMarkdownIndex index = await ReadIndexAsync(destination);
        Assert.AreEqual(1, index.Version);
        CollectionAssert.AreEqual(new[] { "/", "/empty", "/empty/nested" }, index.Folders.ToArray());
        Assert.HasCount(0, index.Conversations);
        Assert.IsTrue(Directory.Exists(Path.Combine(destination, "empty", "nested")));
        CollectionAssert.AreEqual(new[] { StoreMarkdownIndex.Filename }, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public async Task ExportStore_BatchesAllRowsAndFiltersArchivesWithoutLosingFolders()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        List<Guid> ids = [];
        for (int i = 0; i < 105; i++)
        {
            Conversation conversation = this.NewConversation("Duplicate title", [Build.User($"Message {i}")], path: $"/folder-{i:D3}");
            await store.CreateAsync(conversation);
            ids.Add(conversation.Id);
        }
        Conversation root = this.NewConversation(messages: [Build.User("At root")]);
        Conversation archived = this.NewConversation("Archived", isArchived: true, path: "/archive/empty");
        await store.CreateAsync(root);
        await store.CreateAsync(archived);
        ids.Add(root.Id);
        string destination = this.NewExportDirectory();

        await store.ExportStoreAsync(destination, false, false);

        StoreMarkdownIndex index = await ReadIndexAsync(destination);
        CollectionAssert.AreEquivalent(ids.ToArray(), index.Conversations.Select(c => c.Id).ToArray());
        Assert.HasCount(108, index.Folders);
        Assert.IsTrue(Directory.Exists(Path.Combine(destination, "archive", "empty")));
        Assert.IsFalse(index.Conversations.Any(c => c.Id == archived.Id));
        Assert.AreEqual($"conversation--{root.Id:D}.md", index.Conversations.Single(c => c.Id == root.Id).Filename);
        await AssertInventoryAsync(destination, index);

        await store.ExportStoreAsync(destination, true, true);
        StoreMarkdownIndex all = await ReadIndexAsync(destination);
        Assert.HasCount(107, all.Conversations);
        Assert.IsTrue((await ReadConversationAsync(destination, all.Conversations.Single(c => c.Id == archived.Id))).IsArchived);
        await AssertInventoryAsync(destination, all);
    }

    [TestMethod]
    public async Task ExportStore_NormalizesPortableNamesAndResolvesCollisionsDeterministically()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        string longSegment = new('f', 150);
        string[] folders = ["/a:b/child", "/a?b/child", "/Case", "/case", "/CON.txt", "/NUL", "/LPT¹", "/... ", "/trailing. ", "/東京", "/" + longSegment];
        foreach (string folder in folders)
        {
            await store.CreateFolderAsync(folder);
        }
        Conversation conversation = this.NewConversation("A<>:\"/\\|?*\nTitle. ", [Build.User("text")], path: "/a:b/child");
        Conversation longTitle = this.NewConversation(new string('t', 150));
        Conversation reservedTitle = this.NewConversation("COM1.txt");
        await store.CreateAsync(conversation);
        await store.CreateAsync(longTitle);
        await store.CreateAsync(reservedTitle);
        string first = this.NewExportDirectory();
        string second = this.NewExportDirectory();

        await store.ExportStoreAsync(first, true, false);
        await store.ExportStoreAsync(second, true, false);

        StoreMarkdownIndex index = await ReadIndexAsync(first);
        Assert.AreEqual(await File.ReadAllTextAsync(Path.Combine(first, StoreMarkdownIndex.Filename)),
            await File.ReadAllTextAsync(Path.Combine(second, StoreMarkdownIndex.Filename)));
        foreach (string original in new[] { "/a:b", "/a?b", "/Case", "/case" })
        {
            string suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(original)))[..12];
            string segment = original[1..].Replace(':', '_').Replace('?', '_') + "--" + suffix;
            Assert.IsTrue(Directory.Exists(Path.Combine(first, segment)), original);
        }
        foreach (string segment in new[] { "_CON.txt", "_NUL", "_LPT¹", "folder", "trailing", "東京", new string('f', 120) })
        {
            Assert.IsTrue(Directory.Exists(Path.Combine(first, segment)), segment);
        }
        Assert.AreEqual($"{new string('t', 100)}--{longTitle.Id:D}.md", index.Conversations.Single(c => c.Id == longTitle.Id).Filename);
        Assert.AreEqual($"_COM1.txt--{reservedTitle.Id:D}.md", index.Conversations.Single(c => c.Id == reservedTitle.Id).Filename);
        StoreMarkdownIndex.ConversationEntry entry = index.Conversations.Single(c => c.Id == conversation.Id);
        Assert.AreEqual($"A__________Title--{conversation.Id:D}.md", Path.GetFileName(entry.Filename));
        ConversationData decoded = await ReadConversationAsync(first, entry);
        Assert.AreEqual(conversation.Name, decoded.Name);
        Assert.AreEqual(conversation.Path, decoded.Path);
        await AssertInventoryAsync(first, index);
    }

    [TestMethod]
    [DataRow("index")]
    [DataRow("conversation")]
    [DataRow("directory")]
    public async Task ExportStore_PreflightRejectsExistingTargetsBeforePublishing(string conflict)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation("Title", [Build.User("text")], path: "/child");
        await store.CreateAsync(conversation);
        string destination = this.NewExportDirectory();
        Directory.CreateDirectory(destination);
        string target = conflict switch
        {
            "index" => Path.Combine(destination, StoreMarkdownIndex.Filename),
            "conversation" => Path.Combine(destination, "child", $"Title--{conversation.Id:D}.md"),
            _ => Path.Combine(destination, "child")
        };
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(target, "existing bytes");

        await Assert.ThrowsExactlyAsync<IOException>(() => store.ExportStoreAsync(destination, true, false));

        Assert.AreEqual("existing bytes", await File.ReadAllTextAsync(target));
        CollectionAssert.AreEqual(new[] { target }, Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        Assert.IsFalse(Directory.EnumerateDirectories(destination).Any(p => Path.GetFileName(p).StartsWith(".simulacrum-export-", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("_simulacrum-store.md")]
    [DataRow("conversation-file")]
    [DataRow("suffix")]
    public async Task ExportStore_RejectsRemainingGeneratedCollisionsBeforePublishing(string conflict)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation("Title");
        await store.CreateAsync(conversation);
        if (conflict == "suffix")
        {
            await store.CreateFolderAsync("/a:b");
            await store.CreateFolderAsync("/a?b");
            string suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("/a:b")))[..12];
            await store.CreateFolderAsync("/a_b--" + suffix);
        }
        else
        {
            await store.CreateFolderAsync("/" + (conflict == "conversation-file" ? $"Title--{conversation.Id:D}.md" : conflict));
        }
        string destination = this.NewExportDirectory();

        await Assert.ThrowsExactlyAsync<IOException>(() => store.ExportStoreAsync(destination, true, true));

        Assert.HasCount(0, Directory.GetFileSystemEntries(destination));
    }

    [TestMethod]
    public async Task ExportStore_OverwriteUpdatesIndexAndRetainsUnlistedStaleFiles()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation("Before", [Build.User("first")], path: "/old");
        await store.CreateAsync(conversation);
        string destination = this.NewExportDirectory();
        await store.ExportStoreAsync(destination, true, false);
        StoreMarkdownIndex initial = await ReadIndexAsync(destination);
        string stale = Path.Combine(destination, initial.Conversations.Single().Filename);
        await store.UpdateNameAsync(conversation.Id, "After", conversation.UpdatedAt);
        ConversationMetadata metadata = (await store.GetConversationMetadataAsync(conversation.Id))!;
        await store.UpdatePathAsync(conversation.Id, "/new", metadata.UpdatedAt);

        await store.ExportStoreAsync(destination, true, true);

        StoreMarkdownIndex updated = await ReadIndexAsync(destination);
        Assert.AreEqual($"new/After--{conversation.Id:D}.md", updated.Conversations.Single().Filename);
        Assert.IsTrue(File.Exists(stale));
        Assert.AreEqual("/new", (await ReadConversationAsync(destination, updated.Conversations.Single())).Path);
        await AssertInventoryAsync(destination, updated);
        metadata = (await store.GetConversationMetadataAsync(conversation.Id))!;
        await store.UpdateFlagsAsync(conversation.Id, null, true, metadata.UpdatedAt);
        await store.ExportStoreAsync(destination, false, true);
        Assert.HasCount(0, (await ReadIndexAsync(destination)).Conversations);
        Assert.IsTrue(File.Exists(stale));
    }

    [TestMethod]
    public async Task ExportConversation_UsesExactFilenameAndPreservesDurableDataAfterReopen()
    {
        string database = this.NewDbPath();
        Conversation conversation = this.NewConversation("Ignored filename", path: "/Original/東京", isFavorite: true, isArchived: true,
            messages: [new ChatMessage(ChatRole.User, [new TextContent("Question"), new DataContent(new byte[] { 0, 128, 255 }, "image/png") { Name = "image.png" }]),
                new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("Reason") { ProtectedData = "protected" },
                    new FunctionCallContent("correlation", "lookup", new Dictionary<string, object?> { ["opaque"] = new { value = 42 } })]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("correlation", "Readable result")])
                { AdditionalProperties = new AdditionalPropertiesDictionary { ["application.replay"] = new { payload = "opaque" } } }]);
        using (SqliteConversationStore initial = await this.CreateStoreAsync(database))
        {
            await initial.CreateAsync(conversation);
        }
        using SqliteConversationStore store = await this.CreateStoreAsync(database);
        string filename = Path.Combine(this.NewExportDirectory(), "parent", "exact.custom");

        await store.ExportConversationAsync(conversation.Id, filename);

        string original = await File.ReadAllTextAsync(filename);
        ConversationData decoded = ConversationMarkdownCodec.Decode(original);
        Assert.AreEqual(JsonSerializer.Serialize(await store.GetConversationAsync(conversation.Id), AIJsonUtilities.DefaultOptions),
            JsonSerializer.Serialize(decoded, AIJsonUtilities.DefaultOptions));
        await Assert.ThrowsExactlyAsync<IOException>(() => store.ExportConversationAsync(conversation.Id, filename));
        Assert.AreEqual(original, await File.ReadAllTextAsync(filename));
        await File.WriteAllTextAsync(filename, "replace me");
        await store.ExportConversationAsync(conversation.Id, filename, true);
        Assert.AreEqual(original, await File.ReadAllTextAsync(filename));
        Assert.HasCount(1, Directory.GetFiles(Path.GetDirectoryName(filename)!));
    }

    [TestMethod]
    public async Task ExportConversation_MissingIdAndPreCancellationDoNotCreateOutput()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        string destination = this.NewExportDirectory();
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => store.ExportConversationAsync(Guid.NewGuid(), Path.Combine(destination, "missing.md")));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.ExportStoreAsync(destination, true, false, cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.ExportConversationAsync(Guid.NewGuid(), Path.Combine(destination, "cancelled.md"), cancellationToken: cancellation.Token));
        Assert.IsFalse(Directory.Exists(destination));
    }

    [TestMethod]
    public async Task ExportConversation_ConcurrentNoOverwritePublishersKeepOneCompleteFile()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation first = this.NewConversation("First", [Build.User(new string('a', 64 * 1024))]);
        Conversation second = this.NewConversation("Second", [Build.User(new string('b', 64 * 1024))]);
        await store.CreateAsync(first);
        await store.CreateAsync(second);
        string filename = Path.Combine(this.NewExportDirectory(), "race.md");
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Exception?> Publish(Guid id) => Task.Run(async () =>
        {
            await start.Task;
            try
            {
                await store.ExportConversationAsync(id, filename);
                return (Exception?)null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        });
        Task<Exception?> firstTask = Publish(first.Id);
        Task<Exception?> secondTask = Publish(second.Id);
        start.SetResult();

        Exception?[] results = await Task.WhenAll(firstTask, secondTask);

        Assert.HasCount(1, results.Where(e => e is null));
        Assert.IsInstanceOfType<IOException>(results.Single(e => e is not null));
        Guid winner = results[0] is null ? first.Id : second.Id;
        ConversationData decoded = ConversationMarkdownCodec.Decode(await File.ReadAllTextAsync(filename));
        Assert.AreEqual(winner, decoded.Id);
        Assert.AreEqual(JsonSerializer.Serialize(await store.GetConversationAsync(winner), AIJsonUtilities.DefaultOptions),
            JsonSerializer.Serialize(decoded, AIJsonUtilities.DefaultOptions));
        Assert.HasCount(1, Directory.GetFiles(Path.GetDirectoryName(filename)!));
    }

    [TestMethod]
    public async Task ExportStore_UsesOneSnapshotWhileAnotherStoreMutates()
    {
        string database = this.NewDbPath();
        WriteGate gate = new(command => command.CommandText.Contains("FROM \"Conversations\"", StringComparison.Ordinal));
        using SqliteConversationStore exporter = await StoreTransactionTestSupport.CreateAsync(database, this.Time, gate);
        using SqliteConversationStore writer = await this.CreateStoreAsync(database);
        Conversation conversation = this.NewConversation("Before", [Build.User("first")], path: "/before/empty");
        await writer.CreateAsync(conversation);
        string destination = this.NewExportDirectory();
        gate.Arm();
        Task export = Task.Run(() => exporter.ExportStoreAsync(destination, false, false));
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await writer.MoveFolderAsync("/before", "/after");
            ConversationMetadata metadata = (await writer.GetConversationMetadataAsync(conversation.Id))!;
            await writer.UpdateFlagsAsync(conversation.Id, null, true, metadata.UpdatedAt);
            await writer.AppendMessagesAsync(conversation.Id, [Build.Assistant("later")], 1);
            await writer.CreateAsync(this.NewConversation("Later", path: "/later"));
        }
        finally
        {
            gate.Release.TrySetResult();
            await export.WaitAsync(TimeSpan.FromSeconds(10));
        }

        StoreMarkdownIndex index = await ReadIndexAsync(destination);
        CollectionAssert.AreEqual(new[] { "/", "/before", "/before/empty" }, index.Folders.ToArray());
        Assert.HasCount(1, index.Conversations);
        ConversationData decoded = await ReadConversationAsync(destination, index.Conversations.Single());
        Assert.AreEqual(conversation.Path, decoded.Path);
        Assert.IsFalse(decoded.IsArchived);
        Assert.HasCount(1, decoded.Messages);
        Assert.AreEqual("first", decoded.Messages.Single().Text);
        await AssertInventoryAsync(destination, index);
    }

    [TestMethod]
    public async Task ExportStore_CancellationAfterStagingPreservesPreviousBackup()
    {
        string database = this.NewDbPath();
        WriteGate gate = new(command => command.CommandText.Contains("FROM \"Conversations\"", StringComparison.Ordinal)
                                        && Regex.Match(command.CommandText, @"OFFSET (\S+)") is { Success: true } offset
                                        && Equals(command.Parameters[offset.Groups[1].Value].Value, 100));
        using SqliteConversationStore store = await StoreTransactionTestSupport.CreateAsync(database, this.Time, gate);
        await store.CreateAsync(this.NewConversation("Original"));
        string destination = this.NewExportDirectory();
        await store.ExportStoreAsync(destination, true, false);
        string originalIndex = await File.ReadAllTextAsync(Path.Combine(destination, StoreMarkdownIndex.Filename));
        for (int i = 0; i < 100; i++)
        {
            await store.CreateAsync(this.NewConversation($"Later {i}"));
        }
        using CancellationTokenSource cancellation = new();
        // Pause page two only after the first 100 complete documents have been staged.
        gate.Arm();
        Task export = Task.Run(() => store.ExportStoreAsync(destination, true, true, cancellation.Token));
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            string staging = Directory.GetDirectories(destination, ".simulacrum-export-*").Single();
            Assert.HasCount(100, Directory.GetFiles(staging));
            cancellation.Cancel();
        }
        finally
        {
            gate.Release.TrySetResult();
            await Assert.ThrowsAsync<OperationCanceledException>(() => export);
        }
        Assert.AreEqual(originalIndex, await File.ReadAllTextAsync(Path.Combine(destination, StoreMarkdownIndex.Filename)));
        Assert.HasCount(2, Directory.GetFiles(destination));
        Assert.HasCount(0, Directory.GetDirectories(destination));
        await AssertInventoryAsync(destination, await ReadIndexAsync(destination));
    }

    private string NewExportDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"sim-markdown-{Guid.NewGuid():N}");
        this.exportDirectories.Add(directory);
        return directory;
    }

    private static async Task<StoreMarkdownIndex> ReadIndexAsync(string destination)
    {
        string markdown = await File.ReadAllTextAsync(Path.Combine(destination, StoreMarkdownIndex.Filename));
        int footer = markdown.LastIndexOf(StoreMarkdownIndex.FooterPrefix, StringComparison.Ordinal);
        Assert.IsTrue(footer > 0);
        string payload = markdown.TrimEnd()[(footer + StoreMarkdownIndex.FooterPrefix.Length)..^4];
        return JsonSerializer.Deserialize<StoreMarkdownIndex>(Convert.FromBase64String(payload), AIJsonUtilities.DefaultOptions)!;
    }

    private static async Task<ConversationData> ReadConversationAsync(string destination, StoreMarkdownIndex.ConversationEntry entry)
        => ConversationMarkdownCodec.Decode(await File.ReadAllTextAsync(Path.Combine(destination, entry.Filename)));

    private static async Task AssertInventoryAsync(string destination, StoreMarkdownIndex index)
    {
        Assert.HasCount(index.Conversations.Count, index.Conversations.Select(c => c.Filename).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        foreach (StoreMarkdownIndex.ConversationEntry entry in index.Conversations)
        {
            Assert.IsFalse(Path.IsPathRooted(entry.Filename));
            Assert.IsFalse(entry.Filename.Contains('\\'));
            byte[] bytes = await File.ReadAllBytesAsync(Path.Combine(destination, entry.Filename));
            Assert.AreEqual(Convert.ToHexStringLower(SHA256.HashData(bytes)), entry.Checksum);
            Assert.AreEqual(entry.Id, ConversationMarkdownCodec.Decode(Encoding.UTF8.GetString(bytes)).Id);
        }
    }
}
