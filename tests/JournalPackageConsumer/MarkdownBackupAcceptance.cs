using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite;
using Simulacrum.AI.Storage.Sqlite.Tests;
using Simulacrum.AI.TestSupport;

internal static class MarkdownBackupAcceptance
{
    internal static async Task RunAsync(IConversationStore source, SqliteConversationStore journalSource, Guid journaledConversation)
    {
        string workspace = Path.Combine(Path.GetTempPath(), $"sim-markdown-consumer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        try
        {
            ConversationData fixture = MarkdownConversationFixture.Create();
            using ConsumerClient client = new();
            await source.CreateAsync(new Conversation(fixture.Id, fixture.Name, fixture.Path, fixture.CreatedAt, fixture.UpdatedAt,
                fixture.IsFavorite, fixture.IsArchived, fixture.Messages, client, TimeProvider.System));
            await source.CreateFolderAsync("/empty/東京");
            await source.RecordUsageAsync(new UsageRecord { ConversationId = fixture.Id, InputTokens = 23 });
            ConversationData expected = (await source.GetConversationAsync(fixture.Id))!;
            string singleFile = Path.Combine(workspace, "single", "exact-filename.md");
            await source.ExportConversationAsync(fixture.Id, singleFile);
            try
            {
                await source.ExportConversationAsync(fixture.Id, singleFile);
                throw new InvalidOperationException("No-overwrite export unexpectedly succeeded.");
            }
            catch (IOException) { }
            await source.ExportConversationAsync(fixture.Id, singleFile, overwrite: true);
            string singleDatabase = Path.Combine(workspace, "single.db");
            using (SqliteConversationStore single = await SqliteConversationStoreFactory.CreateAsync(singleDatabase))
            {
                IConversationStore forwarded = new PublicHistoryStore(single);
                if (await forwarded.ImportConversationAsync(singleFile) != fixture.Id)
                    throw new InvalidOperationException("Single-file restore replaced the conversation ID.");
            }
            using (SqliteConversationStore single = await SqliteConversationStoreFactory.CreateAsync(singleDatabase))
            {
                AssertEqual(expected, (await single.GetConversationAsync(fixture.Id))!);
            }

            string backup = Path.Combine(workspace, "backup");
            await source.ExportStoreAsync(backup, includeArchived: true, overwrite: false);
            await source.ExportStoreAsync(backup, includeArchived: true, overwrite: true);
            IReadOnlyList<ConversationMetadata> inventory = await source.GetConversationsAsync(new ConversationQuery { Filter = ConversationFilter.All, Limit = 200 });
            List<ConversationData> conversations = [];
            foreach (ConversationMetadata row in inventory) conversations.Add((await source.GetConversationAsync(row.Id))!);
            string[] folders = (await source.GetFoldersAsync(recursive: true)).ToArray();
            Guid evidence = (await journalSource.Journal.QueryReviewsAsync(new ExecutionReviewQuery(
                ConversationId: journaledConversation, Status: ExecutionTurnStatus.Completed, IncludeReviewed: true))).Records.First().TurnId;
            string restoredDatabase = Path.Combine(workspace, "restored.db");
            using (SqliteConversationStore restored = await SqliteConversationStoreFactory.CreateAsync(restoredDatabase))
            {
                await new PublicHistoryStore(restored).ImportStoreAsync(backup);
            }
            using (SqliteConversationStore reopened = await SqliteConversationStoreFactory.CreateAsync(restoredDatabase))
            {
                if ((await reopened.GetConversationsAsync(new ConversationQuery { Filter = ConversationFilter.All, Limit = 200 })).Count != conversations.Count)
                    throw new InvalidOperationException("Directory restore changed the conversation inventory.");
                foreach (ConversationData data in conversations) AssertEqual(data, (await reopened.GetConversationAsync(data.Id))!);
                if (!folders.SequenceEqual(await reopened.GetFoldersAsync(recursive: true)))
                    throw new InvalidOperationException("Directory restore changed the original folder hierarchy.");
                if ((await reopened.GetUsageAsync(new UsageQuery())).Count != 0 || await reopened.Journal.GetReviewAsync(evidence) is not null)
                    throw new InvalidOperationException("Backup restored excluded usage or execution evidence.");
                if ((await reopened.SearchAsync("correlation", new ConversationQuery { Filter = ConversationFilter.All })).Count != 1)
                    throw new InvalidOperationException("Directory restore did not rebuild searchable message text.");
            }
            Console.WriteLine("Packed consumer: Markdown directory/single-file export, overwrite, forwarding, import/reopen, durable content and backup boundaries passed.");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            string resolved = Path.GetFullPath(workspace);
            if (!resolved.Equals(Path.Combine(Path.GetTempPath(), Path.GetFileName(workspace)), StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe consumer cleanup path.");
            Directory.Delete(resolved, recursive: true);
        }
    }

    private static void AssertEqual(ConversationData expected, ConversationData actual)
    {
        if (JsonSerializer.Serialize(expected, AIJsonUtilities.DefaultOptions) != JsonSerializer.Serialize(actual, AIJsonUtilities.DefaultOptions))
            throw new InvalidOperationException($"Packed backup round trip changed conversation {expected.Id}.");
    }
}
