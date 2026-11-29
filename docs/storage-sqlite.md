# Simulacrum.AI.Storage.Sqlite

`Simulacrum.AI.Storage.Sqlite` is the optional SQLite + Entity Framework Core persistence package for Simulacrum.AI conversations and tool-execution evidence.

- Implements `IConversationStore`
- Registers `IConversationService` through `AddSqliteConversations(...)`
- Exposes the cached `ToolExecutionJournal` facade and atomic history/journal completion
- Publishes as a separate NuGet package so EF Core and SQLite stay optional for consumers of `Simulacrum.AI`

## Install And Use

```bash
dotnet add package Simulacrum.AI.Storage.Sqlite
```

Dependency injection:

```csharp
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddSqliteConversations("chats.db");
// or: services.AddSqliteConversations(o => o.DatabasePath = "chats.db");
// or: services.AddSqliteConversations(o => o.ConnectionString = "Data Source=chats.db;Foreign Keys=True");

await using ServiceProvider app = services.BuildServiceProvider();
```

Manual construction:

```csharp
using Simulacrum.AI.Storage.Sqlite;

using SqliteConversationStore store = await SqliteConversationStoreFactory.CreateAsync("chats.db");
```

The DI store migrates the schema on first use; `CreateAsync` initializes it before returning. Initialization also enables WAL journaling. It never silently deletes or replaces an existing database. The current supported schema upgrades additively; historical pre-hierarchy databases require export/import or an explicit development reset; see [Migrations](#migrations). See the [conversation guide](conversations.md) for creating, continuing, streaming, and querying conversations.

## Package Layout

The implementation lives under `src/Storage/Sqlite/`:

- `SqliteConversationStore.cs`: the `IConversationStore` implementation
- `Extensions/SqliteConversationServiceCollectionExtensions.cs`: `AddSqliteConversations(...)`
- `SqliteConversationStoreFactory.cs`: non-DI entry point
- `SqliteConversationStoreOptions.cs`: path or connection-string configuration
- `ConversationDbContext.cs`, `Entities/`, `Mapping/`: EF model and persistence mapping
- `Migrations/`: EF Core migrations, including the raw SQL used for FTS5

## Stored Data

The schema persists:

- persistent folders, including empty folders and a single root `/`
- conversation metadata with a required containing-folder `Path`
- ordered messages and their content parts
- append-only usage records
- execution turns and ordered tool attempts, separate from model history and search
- an FTS5 virtual table used for title and message-text search

Each `AIContent` part is stored as its own row with a type discriminator and JSON payload. Plain text parts also keep extracted text for search. Provider runtime state held in `RawRepresentation` is not persisted.

Timestamps are stored as fixed-width UTC ISO-8601 text so they sort chronologically and can serve as exact optimistic-concurrency tokens.

Folder paths and parent references use case-sensitive `BINARY` collation. Conversations
reference their containing folder, and restricted foreign keys prevent dangling references.
The `(Path, UpdatedAt)` index supports folder-scoped queries. Conversation deletion cascades
to messages and content and cleans up FTS; usage records have no conversation foreign key
and remain as history. Execution journals also have no conversation foreign key and survive
single/bulk conversation deletion and recursive folder deletion until explicit purge.

## Execution Journaling And Retention

`AddSqliteConversations(...)` registers one singleton `SqliteConversationStore` and aliases its
history and journal roles to that instance. Resolve `ToolExecutionJournal` from DI or obtain the
cached `store.Journal` facade from `SqliteConversationStoreFactory.CreateAsync(...)`. Automatic
journaling stays disabled until `AddToolExecutionJournaling(...)`; explicit service/manual and
raw scopes can journal with that switch disabled.

Successful store-backed turns commit ordinary messages, FTS changes, and journal completion in
one SQLite transaction. No transaction spans model or tool awaits. Incomplete evidence never
enters ordinary history/search. Raw/in-memory scopes complete only their evidence, without a
history commit. Required journal writes fail closed; review and acknowledgement execute no tools.

There is no automatic retention or purge on acknowledgement/deletion. Use `Journal.PurgeAsync`
with a freshly issued review to delete one turn. Explicit `Journal.PurgeOrphanedAsync()` removes
all non-active conversation-backed orphans (including failed creation) and reports turn/attempt
and skipped-active counts. It excludes surviving conversations, raw/in-memory/unassociated
evidence, and active turns regardless of age. Quiesce execution before opting into
`allowActiveTurns: true`; an optional `createdBefore` cutoff is strict. The maintenance transaction
reevaluates eligibility and preserves surviving history, search, and usage. Purge removes rows;
SQLite compaction, secure erasure, and file reset are separate operations.

Applications own access and storage policy for potentially sensitive tool payloads. See the
[execution-journal guide](tool-execution-journal.md) for configuration, observed-outcome semantics,
streaming capture obligations, typed review, acknowledgement races, and explicit cleanup examples.

## Paths, Queries, And Folders

`Path` identifies the containing folder, while `Name` is the title. New conversations default
to `/`; an explicit creation path creates missing ancestors atomically with the conversation.
Paths must be absolute and canonical: single forward slashes, no trailing slash except root,
no `.`/`..` segments, backslashes, or control characters. Invalid paths throw
`ArgumentException` before model invocation or writes. Case, spaces, Unicode, and wildcard
characters are preserved literally, without trimming or normalization.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

using IServiceScope scope = app.CreateScope();
IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
IConversationStore store = scope.ServiceProvider.GetRequiredService<IConversationStore>();
Guid id = await service.CreateConversationAsync(null, null, path: "/projects/東京");

ConversationQuery subtree = new()
{
    Path = "/projects",
    IncludeDescendants = true,
    Filter = ConversationFilter.All,
    Limit = 20,
};
IReadOnlyList<ConversationMetadata> recent = await store.GetConversationsAsync(subtree);
IReadOnlyList<ConversationMetadata> hits = await store.SearchAsync("design", subtree);
IReadOnlyList<ConversationMetadata> rawHits = await store.SearchRawAsync("design OR review", subtree);

await store.CreateFolderAsync("/projects/empty");
IReadOnlyList<string> children = await store.GetFoldersAsync("/projects");
IReadOnlyList<string> descendants = await store.GetFoldersAsync("/projects", recursive: true);
await store.TryMoveAsync(id, "/projects/review");
await store.MoveFolderAsync("/projects", "/archive/projects");
await store.DeleteFolderAsync("/archive/projects/empty");

// Explicit opt-in: deletes folders, conversations, messages, and content in this subtree.
// Usage records and execution journals are preserved.
await store.DeleteFolderAsync("/archive/projects", recursive: true);
```

A null query path selects all folders; a specified path selects direct conversations unless
`IncludeDescendants` is true. `Path = "/"` without descendants selects only root conversations.
All three query methods apply folder and flag filters before sorting and paging. Descendant
matching uses case-sensitive equality and slash-bounded literal prefixes: `/a` excludes `/ab`
and `/A`, and `%` and `_` have no pattern meaning. Missing listing paths return empty lists.

Folder listing excludes the requested folder and sorts paths in ascending ordinal order.
Creation is idempotent, including root, and empty folders persist. Root cannot be moved or
deleted. Folder moves take a final destination path, create its ancestors, preserve IDs and
transcripts, and keep empty source parents. Existing destinations and moves into the source
subtree throw `InvalidOperationException`; existing same-path moves are no-ops. Missing
mutation sources throw `KeyNotFoundException`. Nonrecursive deletion requires a folder with
no conversations or child folders and otherwise throws `InvalidOperationException`.

## Search And Concurrency

`SearchAsync(...)` treats input as a literal phrase by quoting and escaping it for SQLite FTS5. `SearchRawAsync(...)` accepts a raw FTS5 expression for advanced callers and throws `ArgumentException` for malformed expressions.

The store follows the `IConversationStore` concurrency contract exactly:

- name, flag, path, and conditional deletion writes use `UpdatedAt` as the optimistic-concurrency token
- appends use the expected next message order index as the token
- successful name, flag, path, and append writes always advance `UpdatedAt` to a strictly greater value, even under a frozen clock
- same-path conversation moves advance the token; subtree moves advance every moved conversation's token

Read the current token with `GetConversationMetadataAsync` or `GetConversationAsync` and
pass it to `UpdatePathAsync(id, path, expectedUpdatedAt, cancellationToken)` or the other
conditional methods. Stale tokens throw `ConcurrencyConflictException`; missing conversations
throw `KeyNotFoundException`. `TryMoveAsync`, `TryRenameAsync`, `TrySetFlagsAsync`, and
`TryDeleteAsync` re-read and retry once, returning `Ok`, `NotFound`, or `Conflict`.

Folder operations use paths without folder IDs or version tokens. The store starts non-deferred
SQLite write transactions and enlists EF Core before reading mutable state. Competing writes
through separate store instances sharing a database therefore serialize. Ancestor creation
does not duplicate folders; moves and recursive deletion cannot expose partial subtrees.
A move racing a metadata edit using the same token allows one write and rejects the stale
one. A folder move racing an append can preserve both changes because appends check the
message index; two appends at the same index conflict. Creation racing recursive deletion
either commits before deletion and is removed, or commits afterward and recreates ancestors.

Loaded domain objects and data records retain their snapshot paths until reloaded. Service
continuation, streaming, and background naming preserve the current stored location, including
moves during generation. A naming write still uses a conditional token and can conflict with
a move or another edit after its metadata read.

Cancellation before transaction commit rolls back all changes in that transaction, including
folders, conversation paths and tokens, messages, content, and FTS updates. Conversation
creation/moves and subtree operations perform their folder changes in the same transaction.
Usage recording is a separate append-only operation, as in other service flows.

## Lifetime And DI

`AddSqliteConversations(...)` registers a pooled `IDbContextFactory<ConversationDbContext>` and a singleton `IConversationStore`, then calls `AddConversations()` to register the scoped service and context builder. Supply logging and an `IChatClient` for each conversation turn. The store creates a short-lived `DbContext` per operation, which is safe for normal request flow and for background scopes created by `ConversationService`.

## Packaging And Versioning

`Simulacrum.AI` and `Simulacrum.AI.Storage.Sqlite` publish separately and version independently.

- `publish-simulacrum-ai.yml` publishes the main package
- `publish-simulacrum-ai-storage-sqlite.yml` publishes the storage package
- `StoragePackageVersion` controls the storage NuGet version and DLL metadata during build and pack
- `SimulacrumAiVersion` versions all AI assemblies built from source and controls the minimum emitted dependency on `Simulacrum.AI`; the default dependency is **1.5.0**, which supplies its bundled journal contracts

Pass both properties during compilation and packing, for example:

```bash
dotnet pack src/Storage/Sqlite/Sqlite.csproj -c Release -o artifacts/pack /p:StoragePackageVersion=1.3.4 /p:SimulacrumAiVersion=1.7.2
```

The SQLite DLL receives assembly/file version `1.3.4.0` and product version `1.3.4+<commit>`;
the AI assemblies keep their separate `1.7.2` release identity. For prereleases, assembly/file
versions omit the prerelease label while product versions retain it. If packing with `--no-build`,
supply these same properties to the preceding restore, build, and test commands. See
[release versions](packages.md#release-versions) for the shared policy and AI packing commands.

That lets the storage package rev independently while still expressing which core package version it requires.
In the generated nuspec, a dependency version like `1.3.1` is already a NuGet lower bound, effectively
`[1.3.1,)`, not an exact pin. Consumers therefore do not need a new `Simulacrum.AI.Storage.Sqlite` release
just to permit newer `Simulacrum.AI` versions. The practical caveat is restore behavior: with
`PackageReference`, NuGet typically resolves the lowest applicable version unless the consumer or another
dependency asks for a higher one, so this does not make consumers auto-upgrade to the latest core package.

## Migrations

The supported schema starts at `20261116221642_InitialCreate`, replacing both historical
migrations. It includes folders, conversation paths, publisher defaults/indexes, and all FTS5
tables and triggers. `UsageRecords.Publisher` defaults to `"unknown"`; publishers are never
inferred from provider names.

The additive `20261119144637_AddToolExecutionJournal` migration adds `ExecutionTurns` and
`ToolExecutions`. Fresh databases apply both migrations; existing hierarchy databases apply
the pending journal migration, preserving history, folders, content, usage and search rows.
Journal evidence has no conversation foreign key or FTS integration. The cached
`SqliteConversationStore.Journal` facade provides review,
acknowledgement and explicit purge; execution uses raw scopes or conversation-service turns.
Complete current-turn snapshots are appended at boundaries, so payloads grow with
turn size and boundary count. Transcript and result payloads are not truncated; flattened
diagnostic fields are capped at 4,096 characters with a truncation marker. Retention is explicit;
evidence is not automatically removed when a conversation is deleted. See the
[execution-journal guide](tool-execution-journal.md).

**Pre-hierarchy development databases must be recreated or exported/imported.** There is no upgrade migration from
that earlier schema. Initialization applies migrations but never silently deletes or replaces
an existing database; an incompatible old database fails initialization with its data retained.

To reset a development database:

1. Stop the application and close every connection or store using the database.
2. Back up any data you want to keep. Configure a new `DatabasePath` to retain the old file,
   or explicitly remove the old database and its `-wal` and `-shm` sidecars after closing it.
3. Start the application with the new or cleared path. First use applies both supported
   migrations and seeds exactly one root folder.

Do not use this reset to discard data that needs to be retained; keep that database separately
and arrange an explicit export/import before adopting the fresh schema.

`Microsoft.EntityFrameworkCore.Design` normally turns `GenerateRuntimeConfigurationFiles` on so `dotnet ef` can run the library as a startup project. This package turns that flag back off to avoid leaking a `runtimeconfig.json` into the published NuGet package.

To generate a migration:

```bash
dotnet build src/Storage/Sqlite/Sqlite.csproj /p:GenerateRuntimeConfigurationFiles=true
dotnet ef migrations add <Name> -p src/Storage/Sqlite/Sqlite.csproj -s src/Storage/Sqlite/Sqlite.csproj --no-build
```

If a migration changes search behavior, add the required FTS5 and trigger SQL to the generated migration just as `InitialCreate` does.

## Tests

The SQLite package has offline coverage in `tests/Storage.Sqlite.Tests/`, including:

- CRUD and content-part round-tripping
- optimistic concurrency behavior
- two-store races for ancestor creation, moves versus metadata edits, folder moves versus appends, and recursive deletion versus creation
- cancellation after writes but before commit, with exact row comparisons including FTS
- folder creation, listing, subtree moves, recursive deletion, and case/Unicode boundaries
- listing, sorting, paging, and search
- usage-record queries
- end-to-end `ConversationService` flows over the real SQLite store
- nested creation and reopening, snapshot paths, moves during continuation/streaming, and background naming after moves
- fresh-schema initialization and preservation of incompatible existing databases
- additive journal migration, detached payloads, corrupt-payload diagnostics, and reopen durability
- journal revision races, atomic history completion, failure cleanup, manual streaming, and explicit retention
- forced child-process termination/restart without tool replay and compiling public-API guide examples

Run `./scripts/Test-ToolExecutionJournal.ps1` from the repository root for the offline
verification matrix and both packed-package checks, including a fresh public-API consumer.
The separate [live conversation integration suite](../tests/Integration.Tests/README.md)
exercises cloud/native clients over SQLite and requires its documented credentials or models.

The [conversation guide's public API changes](conversations.md#public-api-changes) lists the
new path fields, changed constructor/creation signatures, and required custom-store methods.
Positional creation calls must include the path immediately before the cancellation token;
there are no compatibility overloads.
