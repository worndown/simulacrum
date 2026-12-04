using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreFolderQueryTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task FolderFilters_AreExactRecursiveCaseSensitiveAndLiteral(int method)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        string[] paths = ["/", "/a", "/a/deep", "/a/deep/leaf", "/ab", "/ab/deep", "/A", "/A/deep", "/日本語🦊%_*?[]", "/日本語🦊%_*?[]/e\u0301", "/日本語🦊plain", "/日本語🦊%_*?[]suffix", "/é", "/e\u0301", "/ space ", "/space"];
        List<Conversation> conversations = [];
        foreach (string path in paths)
        {
            Conversation conversation = this.NewConversation("needle " + conversations.Count, [Build.User("needle message")], path: path);
            conversations.Add(conversation);
            await store.CreateAsync(conversation);
        }

        foreach (string path in paths.Append("/missing"))
        {
            foreach (bool recursive in new[] { false, true })
            {
                ConversationQuery query = new() { Path = path, IncludeDescendants = recursive, Limit = 100, Filter = ConversationFilter.All };
                Guid[] expected = conversations.Where(c => c.Path == path || (recursive && c.Path.StartsWith(path == "/" ? path : path + "/", StringComparison.Ordinal)))
                    .Select(c => c.Id).ToArray();
                IReadOnlyList<ConversationMetadata> actual = await QueryAsync(store, method, query);
                CollectionAssert.AreEquivalent(expected, actual.Select(c => c.Id).ToArray(), $"Method {method}, path '{path}', recursive {recursive}");
                foreach (ConversationMetadata metadata in actual)
                {
                    Assert.AreEqual(conversations.Single(c => c.Id == metadata.Id).Path, metadata.Path);
                }
            }
        }

        foreach (bool recursive in new[] { false, true })
        {
            Assert.HasCount(paths.Length, await QueryAsync(store, method, new ConversationQuery { IncludeDescendants = recursive, Limit = 100 }));
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task FolderFilters_CombineWithAllFlagsSortsAndPaging(int method)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        List<ConversationMetadata> metadata = [];
        string[] paths = ["/a", "/a/deep", "/ab", "/A", "/"];
        foreach (string path in paths)
        {
            for (int i = 0; i < 4; i++)
            {
                Conversation conversation = this.NewConversation("needle " + (char)('Z' - metadata.Count), [Build.User("needle text")], isFavorite: i % 2 == 0, isArchived: i >= 2, path: path);
                await store.CreateAsync(conversation);
                metadata.Add((await store.GetConversationMetadataAsync(conversation.Id))!);
                this.Time.Advance(TimeSpan.FromSeconds(1));
            }
        }

        // Make UpdatedAt ordering differ from CreatedAt ordering.
        foreach (ConversationMetadata original in metadata.Where((_, i) => i % 3 == 0).ToArray())
        {
            await store.UpdateNameAsync(original.Id, original.Name!, original.UpdatedAt);
            metadata[metadata.FindIndex(c => c.Id == original.Id)] = (await store.GetConversationMetadataAsync(original.Id))!;
            this.Time.Advance(TimeSpan.FromSeconds(1));
        }

        foreach (bool recursive in new[] { false, true })
        foreach (ConversationFilter filter in Enum.GetValues<ConversationFilter>())
        foreach (ConversationSortField sort in Enum.GetValues<ConversationSortField>())
        foreach (SortDirection direction in Enum.GetValues<SortDirection>())
        {
            ConversationQuery query = new() { Path = "/a", IncludeDescendants = recursive, Filter = filter, SortBy = sort, Direction = direction, Offset = 1, Limit = 2 };
            IEnumerable<ConversationMetadata> expected = metadata.Where(c => c.Path == "/a" || (recursive && c.Path.StartsWith("/a/", StringComparison.Ordinal)));
            expected = filter switch
            {
                ConversationFilter.Active => expected.Where(c => !c.IsArchived),
                ConversationFilter.Archived => expected.Where(c => c.IsArchived),
                ConversationFilter.Favorites => expected.Where(c => c.IsFavorite),
                _ => expected
            };
            IOrderedEnumerable<ConversationMetadata> ordered = sort switch
            {
                ConversationSortField.CreatedAt => direction == SortDirection.Ascending ? expected.OrderBy(c => c.CreatedAt) : expected.OrderByDescending(c => c.CreatedAt),
                ConversationSortField.Name => direction == SortDirection.Ascending ? expected.OrderBy(c => c.Name, StringComparer.Ordinal) : expected.OrderByDescending(c => c.Name, StringComparer.Ordinal),
                _ => direction == SortDirection.Ascending ? expected.OrderBy(c => c.UpdatedAt) : expected.OrderByDescending(c => c.UpdatedAt)
            };
            Guid[] expectedIds = ordered.ThenBy(c => c.Id).Skip(query.Offset).Take(query.Limit).Select(c => c.Id).ToArray();
            IReadOnlyList<ConversationMetadata> actual = await QueryAsync(store, method, query);
            CollectionAssert.AreEqual(expectedIds, actual.Select(c => c.Id).ToArray(), $"Method {method}, recursive {recursive}, {filter}, {sort}, {direction}");
        }
    }

    [TestMethod]
    [DataRow("relative")]
    [DataRow("/trailing/")]
    [DataRow("/a//b")]
    [DataRow("/a/../b")]
    [DataRow("/a/./b")]
    [DataRow("/a\\b")]
    [DataRow("/a\nb")]
    [DataRow("")]
    public async Task InvalidPaths_AreRejectedByAllFolderMutationsAndQueries(string path)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        ConversationQuery query = new() { Path = path };
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.GetConversationsAsync(query));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.SearchAsync("needle", query));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.SearchAsync("", query));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.SearchRawAsync("needle", query));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.GetFoldersAsync(path));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.CreateFolderAsync(path));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.UpdatePathAsync(Guid.NewGuid(), path, this.Time.GetUtcNow()));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.MoveFolderAsync(path, "/valid"));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.MoveFolderAsync("/valid", path));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.DeleteFolderAsync(path));
        Assert.HasCount(0, await store.GetFoldersAsync(recursive: true));
    }

    private static Task<IReadOnlyList<ConversationMetadata>> QueryAsync(SqliteConversationStore store, int method, ConversationQuery query)
        => method switch
        {
            0 => store.GetConversationsAsync(query),
            1 => store.SearchAsync("needle", query),
            _ => store.SearchRawAsync("needle", query)
        };
}