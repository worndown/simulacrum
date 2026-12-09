# Simulacrum.AI.Storage.Sqlite

Optional SQLite + Entity Framework Core persistence for Simulacrum.AI conversations and tool-execution evidence. The package implements `IConversationStore`, registers `IConversationService`, and exposes `ToolExecutionJournal`. EF Core and SQLite remain separate dependencies from the main AI package.

## Install and use

```bash
dotnet add package Simulacrum.AI.Storage.Sqlite
```

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddSqliteConversations("chats.db");
// Alternatively: services.AddSqliteConversations(o => o.ConnectionString = "Data Source=chats.db;Foreign Keys=True");
await using ServiceProvider app = services.BuildServiceProvider();
```

`SqliteConversationStoreOptions` accepts `DatabasePath` or `ConnectionString`. Registration uses one singleton store and a pooled context factory, plus the scoped conversation service. Each operation creates a short-lived context. Pass a configured `IChatClient` to service turns; see [conversations](conversations.md).

For non-DI usage:

```csharp
using Simulacrum.AI.Storage.Sqlite;

using SqliteConversationStore store = await SqliteConversationStoreFactory.CreateAsync("chats.db");
```

The DI store initializes on first use; `CreateAsync` initializes before returning. Initialization applies migrations and enables WAL. It never silently replaces an existing database. Check [migration compatibility](#migrations) before opening an older database.

## Stored data

The schema stores folders (including empty folders and root `/`), conversation metadata/paths, ordered messages and content parts, append-only usage, execution evidence, and an FTS5 title/message-text index.

Each `AIContent` part has a type discriminator and JSON payload; plain text is also extracted for search. SDK runtime objects in `RawRepresentation` are excluded. Timestamps use fixed-width UTC ISO-8601 text for ordering and exact concurrency tokens. Paths use case-sensitive `BINARY` collation and folder foreign keys.

Deleting a conversation cascades to messages, content, and search entries. Usage records and execution evidence have no conversation foreign key and survive conversation/folder deletion until explicitly removed.

## Markdown backup and restore

`IConversationStore` now requires `ExportStoreAsync(destinationPath, includeArchived, overwrite, cancellationToken)` and `ImportStoreAsync(path, cancellationToken)` for directories, plus `ExportConversationAsync(id, filename, overwrite = false, cancellationToken)` and `ImportConversationAsync(filename, cancellationToken)` for individual files. Single-file import returns the restored conversation ID; directory import returns completion only. Custom store implementations must add these four members.

SQLite implements all four operations without a chat client or a new database migration. Imports preserve original identities and commit atomically; import into a fresh store for a complete restore, or into a store whose conversation and message IDs do not overlap the backup.

```csharp
await store.ExportStoreAsync("backup", includeArchived: false, overwrite: false);
await store.ExportConversationAsync(conversationId, "exports/my-conversation.md");

using SqliteConversationStore restored = await SqliteConversationStoreFactory.CreateAsync("restored.db");
await restored.ImportStoreAsync("backup");

// Restore an individual file into another store and load its original conversation ID.
using SqliteConversationStore single = await SqliteConversationStoreFactory.CreateAsync("single.db");
Guid restoredId = await single.ImportConversationAsync("exports/my-conversation.md");
ConversationData? conversation = await single.GetConversationAsync(restoredId);
```

Directory export reads all folders and selected conversations in bounded batches from one SQLite read transaction. It preserves empty folders and the hierarchy even when archived conversations are excluded. Root conversations are written directly in the destination. Generated filenames use `<normalized-title>--<guid>.md`, with `conversation` for empty titles and a 100-character title limit. Folder segments have a 120-character limit. Both use portable Windows-compatible names; colliding sibling folders, including case-only collisions, receive deterministic 12-character SHA-256 suffixes derived from their original paths. Encoded conversation metadata keeps those paths exactly.

`_simulacrum-store.md` contains a brief description and a trailing `<!-- simulacrum-store:<base64> -->` comment. Its version-1 JSON inventory contains `version`, the original `folders` (including `/`), and `conversations` with each `id`, forward-slash relative `filename`, and lowercase SHA-256 `checksum` of the complete UTF-8 file bytes.

Exports create missing directories, stage complete files on the destination volume, then move files into place and publish the index last. Existing targets, including the index, throw `IOException` when `overwrite` is false; publication also prevents overwriting files created after preflight. With `overwrite: true`, matching files are silently replaced. Stale files from earlier exports remain unlisted in the new inventory. An interrupted replacement may leave mixed files; inventory checksums allow import to detect that inconsistency. Single-file export uses the exact supplied filename and creates its parent directory; a missing conversation ID throws `KeyNotFoundException`.

The conversation format contains an escaped single-line title, role headings, quoted user messages, Markdown responses, labelled reasoning, readable tool calls/results, and attachment descriptions. Assistant messages containing reasoning use `**Reasoning**` and `**Response**` labels to separate reasoning from each text section; consecutive text parts form one section. Ordinary replies remain unlabelled, and nested tool outputs retain their tool-result presentation. Its one generated trailing comment has the form `<!-- simulacrum-conversation:<base64> -->`. The Base64 decodes to UTF-8 JSON with `version: 1` and a `conversation` containing every `ConversationData` field and the complete ordered `ChatMessage` graph, serialized with `AIJsonUtilities.DefaultOptions`.

IDs, exact store paths, flags, timestamps, application properties, content discriminators, attachment data/references, correlation IDs, and stored replay envelopes remain in that encoded payload. Original message text remains visible, including technical-looking text. The payload is authoritative: editing the visible Markdown does not change the restored conversation. Unsupported versions throw `NotSupportedException`; malformed exports throw `FormatException`. The codec preserves SQLite's durable content contract, which excludes SDK `RawRepresentation` objects and live exceptions. Usage history and execution journals are outside the backup boundary.

Directory import uses the index when present, verifying every referenced file and checksum and ignoring unlisted files. This excludes stale exports after conversations have been renamed, moved, or archived. Keep the index with the backup: without it, import recursively reads every `.md` file in stable relative-path order, and each must be a valid Simulacrum conversation export. An empty directory without an index is a successful no-op. A complete indexed backup can be moved elsewhere; store paths come from encoded metadata, independently of current file placement. Indexed empty folders are restored even if their physical directories are absent.

All input is validated before writes. Import rejects invalid canonical store paths, inventory paths outside the root or through nested symlinks/junctions, and duplicate conversation or message IDs within the input or already in the destination. Duplicate IDs throw `InvalidOperationException` identifying the ID and source. Missing files/directories retain standard filesystem exceptions. Existing folders are reused and missing ancestors are created. Conversations, content, folders, and search updates commit in one SQLite write transaction; cancellation or any failure rolls back the complete import, including failures after writes. Existing destination usage and execution journals are retained.

Embedded `DataContent` bytes are included; URI and hosted-file attachments preserve their references without fetching external content. The encoded footer is Base64 JSON, not encryption, and may contain private application properties and provider replay data. These are conversation backups, not full database backups: usage records, execution-journal tables, and external attachment services require separate retention if needed.

## Paths, search, and concurrency

The [conversation guide](conversations.md#paths-queries-and-mutations) covers paths, queries, and folder operations. SQLite applies folder/flag filters before sorting and paging. Subtree matching uses literal slash-bounded prefixes, so `/a` excludes `/ab` and `%`/`_` have no wildcard meaning.

`SearchAsync` quotes and escapes a literal FTS5 phrase. `SearchRawAsync` accepts FTS5 expressions and throws `ArgumentException` for malformed syntax.

- Name, flag, path, and conditional deletion writes require the current `UpdatedAt` token. Stale tokens throw `ConcurrencyConflictException`; missing conversations throw `KeyNotFoundException`.
- Appends require the expected next message order index. A move and append can both succeed; two appends using the same index conflict.
- Successful metadata/appending writes strictly advance `UpdatedAt`, including same-path conversation moves. Folder moves advance every moved conversation's token.
- `TryRenameAsync`, `TrySetFlagsAsync`, `TryMoveAsync`, and `TryDeleteAsync` retry once and return `Ok`, `NotFound`, or `Conflict`.

SQLite write transactions serialize mutations across store instances sharing a database. Ancestor creation, subtree moves/deletion, message/content changes, and search updates commit atomically. Cancellation before commit rolls back those changes. Usage recording is a separate append-only operation.

## Execution journaling and retention

Resolve `ToolExecutionJournal` from DI or use the cached `store.Journal` facade. Automatic non-streaming capture is opt-in with `services.AddToolExecutionJournaling()`; explicit grouped service turns and raw scopes work while automatic capture is disabled.

Store-backed journaled turns commit history, search updates, and journal completion in one transaction. No transaction spans model or tool awaits. Interrupted exchanges retain evidence without entering history/search. Raw and in-memory scopes persist only evidence.

There is no automatic purge on acknowledgement or conversation deletion. `Journal.PurgeAsync` removes a turn using a fresh review record. `Journal.PurgeOrphanedAsync()` removes non-active conversation-backed orphans, including failed creation, and reports purged/skipped counts. It retains evidence for surviving conversations and raw/in-memory scopes. Active evidence requires explicit opt-in after execution is quiesced.

Review and cleanup never invoke tools. Applications own access and retention policy for tool payloads. See the [journal guide](tool-execution-journal.md) for observed outcomes, manual/raw workflows, review concurrency, and cleanup examples.

## Compaction

Call `await store.CompactAsync(cancellationToken)` as explicit maintenance after substantial deletion
or journal purging. It runs SQLite `VACUUM` outside a transaction to reclaim unused pages in the
entire database, preserving conversations, folders, usage, execution evidence, and search data.

Schedule compaction during a quiet period. It blocks other writers, can fail on lock contention,
and may need up to twice the database size in free disk space. The store uses WAL, so the main
database file may shrink only after a checkpoint; reclaiming the WAL file itself requires a
separate checkpoint such as `PRAGMA wal_checkpoint(TRUNCATE)` when readers and writers allow it.
Microsoft.Data.Sqlite executes commands synchronously even through async APIs: cancellation is
checked before execution and cannot interrupt a running `VACUUM`.

Custom `IConversationStore` implementations must also implement `CompactAsync`.

## Packaging and versioning

The two packages publish and version independently. `StoragePackageVersion` controls the SQLite package/DLL version; `SimulacrumAiVersion` controls the AI build and minimum emitted dependency. The project's default AI dependency is **1.6.0**, the release containing the required Markdown APIs and internal codec. Prepare both packages from the same source and publish that AI release before the SQLite release; an older AI dependency lacks the contract this SQLite build needs. Chatterbox adoption follows package publication.

```bash
dotnet pack src/AI/AI.csproj -c Release -o artifacts/pack /p:SimulacrumAiVersion=1.6.0
dotnet pack src/Storage/Sqlite/Sqlite.csproj -c Release -o artifacts/pack /p:StoragePackageVersion=1.4.0 /p:SimulacrumAiVersion=1.6.0
```

Use both properties consistently during restore/build/test/pack, especially with `--no-build`. NuGet's bare dependency version is a lower bound, not an exact pin; a newer AI package is allowed but not automatically selected. See [release versions](packages.md#release-versions) for DLL metadata and the shared publishing policy.

The package includes all seven user guides under `docs/`, including embeddings and
reranking, and uses this file as its NuGet README.

## Migrations

Supported databases start at `20261116221642_InitialCreate`, which contains folders, paths, publisher metadata, and FTS5 tables/triggers. `UsageRecords.Publisher` defaults to `"unknown"`; it is not inferred from the host.

`20261119144637_AddToolExecutionJournal` additively adds `ExecutionTurns` and `ToolExecutions`. Existing hierarchy databases apply this pending migration while retaining history, folders, usage, and search. Fresh databases apply both migrations.

**Pre-hierarchy databases require export/import or an explicit development reset.** There is no upgrade from the earlier schema. Incompatible databases fail initialization with their data retained.

For a development reset:

1. Stop the application and close all connections to the database.
2. Back up required data. Choose a new `DatabasePath` to retain the old file, or explicitly remove the database and its `-wal`/`-shm` sidecars.
3. Restart with the new or cleared path; initialization applies both migrations and creates root `/`.

To generate a migration from source, enable runtime configuration for EF tooling:

```bash
dotnet build src/Storage/Sqlite/Sqlite.csproj /p:GenerateRuntimeConfigurationFiles=true
dotnet ef migrations add <Name> -p src/Storage/Sqlite/Sqlite.csproj -s src/Storage/Sqlite/Sqlite.csproj --no-build
```

Normal builds disable that flag to keep `runtimeconfig.json` out of the library package. Add required FTS5/trigger SQL to search-related migrations, as in `InitialCreate`.

## Tests

From the repository root:

```bash
dotnet test tests/Storage.Sqlite.Tests/Storage.Sqlite.Tests.csproj -c Release
./scripts/Test-JournalPackageConsumer.ps1
```

The offline suite covers CRUD/content replay, search, folders, concurrency/cancellation, migrations, and service/journal durability, including forced process exit/restart. Markdown tests cover full export/import/reopen round trips, backup boundaries, naming collisions, archived filtering, snapshots under concurrent mutation, overwrite/stale-file behavior, malformed/checksum/duplicate inputs, and rollback after actual writes. The AI suite renders the checked [all-roles fixture](https://github.com/worndown/simulacrum/blob/master/tests/AI.Tests/Fixtures/Markdown/all-roles.md) with Markdig, verifying headings, quotes, lists, tables, links, and fence boundaries; it writes a browser-viewable HTML document under its output directory's `TestResults/markdown/` for visual inspection.

The package-consumer script verifies journal APIs and directory/single-file Markdown backup/restore through a custom forwarding store against freshly packed NuGet packages. It runs in pull-request verification, both publish workflows, and the manual **Verify journal packages** workflow. [Live integration tests](https://github.com/worndown/simulacrum/blob/master/tests/Integration.Tests/README.md) require their documented cloud credentials or native models.
