# Simulacrum.AI.Storage.Sqlite

A SQLite + Entity Framework Core persistence layer for Simulacrum.AI conversations. It implements
`IConversationStore` and ships a one-call DI entry point that also wires up the existing
`ConversationService` (`IConversationService`). Published as a **separate** NuGet package that depends on
`Simulacrum.AI`, so the heavyweight EF Core / SQLite dependencies stay optional for core consumers.

## Why this exists

`Simulacrum.AI` defines the persistence port `IConversationStore` (`src/AI/Chat/IConversationStore.cs`) and the
orchestrator `ConversationService`, but ships no production store — only an in-memory test double. This package
provides a durable, file-based store: `services.AddSqliteConversations("chats.db")` yields a fully working,
persistent conversation stack.

## Usage

```csharp
// DI — registers the SQLite store AND the conversation service.
services.AddSqliteConversations("chats.db");
// or: services.AddSqliteConversations(o => o.DatabasePath = "chats.db");
// or: services.AddSqliteConversations(o => o.ConnectionString = "Data Source=chats.db;Foreign Keys=True");

// Non-DI — construct (and migrate) directly.
SqliteConversationStore store = await SqliteConversationStoreFactory.CreateAsync("chats.db");
```

The caller supplies the database file path at registration/creation time. The schema is migrated on first use
(lazy, one-time, guarded), which also enables WAL journaling.

## Project layout (`src/Storage/Sqlite/`)

- `Sqlite.csproj` — packable, single-assembly (`Simulacrum.AI.Storage.Sqlite`), `net10.0`.
- `ConversationDbContext.cs` — model, relationships, indexes, and the UTC tick-precise `DateTimeOffset` converter.
- `Entities/` — `ConversationEntity`, `MessageEntity`, `ContentPartEntity`, `UsageRecordEntity` (internal).
- `Mapping/MessageMapper.cs` — `ChatMessage` ⇄ entities via `AIJsonUtilities.DefaultOptions`.
- `SqliteConversationStore.cs` — the `IConversationStore` implementation.
- `Extensions/SqliteConversationServiceCollectionExtensions.cs` — `AddSqliteConversations`.
- `SqliteConversationStoreFactory.cs`, `SqliteConversationStoreOptions.cs`, `Internal/` helpers.
- `DesignTimeConversationDbContextFactory.cs` + `Migrations/` — EF migrations (incl. raw-SQL FTS5).

## Normalized schema

```
Conversations (Id PK, Name?, CreatedAt, UpdatedAt, IsFavorite, IsArchived)
  └─ Messages (Id PK, ConversationId FK→cascade, OrderIndex, Role, AuthorName?, AdditionalPropertiesJson?, CreatedAt)
       └─ ContentParts (Id PK, MessageId FK→cascade, OrderIndex, ContentType, Json, Text?)
UsageRecords (Id PK, ConversationId [not an FK], TurnId, MessageId?, Provider, ModelId, ModelName, Timestamp, *Tokens)
ConversationFts  -- FTS5 virtual table (raw SQL), outside the EF model
```

- Each `AIContent` part is one `ContentParts` row: a type discriminator + the part serialized as JSON; `Text`
  holds extracted plain text (text parts only) for search. `RawRepresentation` (provider runtime state) is not
  persisted.
- `UpdatedAt`/`CreatedAt`/`Timestamp` are stored as **UTC, fixed-width ISO-8601 TEXT** so they compare exactly
  (the concurrency token) and sort chronologically by ordinary text ordering.
- Indexes: `Messages(ConversationId, OrderIndex)` unique; `ContentParts(MessageId, OrderIndex)` unique;
  `Conversations(UpdatedAt | CreatedAt | Name | IsArchived | IsFavorite)`;
  `UsageRecords(Timestamp | ConversationId | TurnId | Provider | ModelId)`.
- **FTS5** (`ConversationFts(body, conversationId UNINDEXED, sourceId UNINDEXED)`): one row per searchable unit —
  a conversation title or a message text part. Triggers keep it in sync (title insert/update/delete on
  `Conversations`; text insert/delete on `ContentParts`). The conversation-delete trigger removes all rows by
  `conversationId`, covering FK-cascade deletes (whose per-child triggers do not fire while `recursive_triggers`
  is off). `SearchAsync` escapes the input into one quoted FTS5 phrase (operators inert); `SearchRawAsync` passes
  a raw FTS5 expression through and surfaces parse errors as `ArgumentException`.

## Optimistic concurrency

Replicates the `IConversationStore` contract exactly:

- `UpdatedAt` (DateTimeOffset) is the metadata token; the message count is the append token.
- Metadata mutations use conditional `ExecuteUpdateAsync`/`ExecuteDeleteAsync` (`WHERE Id == id && UpdatedAt ==
  expected`); 0 rows affected is disambiguated into `ConcurrencyConflictException` (row exists) vs
  `KeyNotFoundException` (it does not).
- `AppendMessagesAsync` runs in a transaction: load conversation → compare message count to
  `expectedNextOrderIndex` → insert → bump `UpdatedAt`.
- The token strictly increases via `max(now, current + 1 tick)`, so it advances even under a frozen clock.

## DbContext lifetime

DI registers a **pooled** `IDbContextFactory<ConversationDbContext>`; the store creates a short-lived context per
operation. This is safe both per-request and from the background auto-naming scope (`ConversationService`
resolves `IConversationStore` from a fresh `IServiceScopeFactory` scope).

## Publishing & independent versioning

`Simulacrum.AI` and this package publish **separately, with independent versions**.

- **Trigger:** `.github/workflows/publish-simulacrum-ai-storage-sqlite.yml` runs on `storage-sqlite-v*` tags
  (+ manual dispatch). That tag does not match the AI workflow's `v*`, so the two never co-publish.
- **Storage version:** supplied at pack time via the custom `/p:StoragePackageVersion` (the reserved
  `Version`/`PackageVersion` are deliberately never passed globally, so they cannot leak into the referenced AI
  project and force lockstep versions).
- **`Simulacrum.AI` dependency version:** the **global** `/p:SimulacrumAiVersion` property. Because it is global,
  it propagates into the referenced `AI.csproj` evaluation at pack time, where its conditional `<Version>` picks
  it up — that is what sets the emitted `Simulacrum.AI` dependency version (NuGet does **not** honor a per
  `ProjectReference` `AdditionalProperties` for this; only the global property works). The single source of truth
  is the `SimulacrumAiVersion` default in `Sqlite.csproj` (currently `1.3.0`); the workflow reads it
  (`dotnet msbuild ... -getProperty:SimulacrumAiVersion`, overridable by a dispatch input) and passes it back as
  the global property. Bump it deliberately when adopting a newer core.
- Result: e.g. `pack /p:StoragePackageVersion=2.0.0 /p:SimulacrumAiVersion=1.3.0` → package `2.0.0` depending on
  `Simulacrum.AI >= 1.3.0`. The workflow validates the nuspec dependency, that no internal `Simulacrum.AI.*`
  assemblies leak (as deps or bundled DLLs), and that the symbols package is present.
- Always pack via the workflow (or pass `/p:SimulacrumAiVersion`); a plain local `dotnet pack` without that
  global flag falls back to AI's own default version.

## Generating migrations

The EF Core Design package sets `GenerateRuntimeConfigurationFiles=true` so `dotnet ef` can run this library as a
startup project, which would leak a `runtimeconfig.json` into the published package. It is therefore turned **off**
in the csproj. To (re)generate a migration, build once with it enabled, then scaffold without rebuilding:

```
dotnet build src/Storage/Sqlite/Sqlite.csproj /p:GenerateRuntimeConfigurationFiles=true
dotnet ef migrations add <Name> -p src/Storage/Sqlite/Sqlite.csproj -s src/Storage/Sqlite/Sqlite.csproj --no-build
```

After generating, add any FTS5/trigger raw SQL to the new migration's `Up`/`Down` (see `InitialCreate`).

## Tests

`tests/Storage.Sqlite.Tests/` (MSTest) — fully offline, each test against a fresh temp-file database with a
`FakeTimeProvider`. Covers CRUD + content-part round-trip, the full optimistic-concurrency contract, listing
sort/filter/paging, FTS search (literal + raw + malformed), cascade delete leaving usage rows, usage queries, and
an end-to-end `ConversationService` run over the real SQLite store.

## Verification

1. `dotnet build Simulacrum.slnx -c Release`
2. `dotnet test tests/Storage.Sqlite.Tests` and `dotnet test tests/AI.Tests`
3. `dotnet pack src/Storage/Sqlite/Sqlite.csproj -c Release /p:StoragePackageVersion=0.1.0 /p:SimulacrumAiVersion=1.3.0`
   then inspect the nuspec: a `Simulacrum.AI >= 1.3.0` dependency (independent of the package version), EF Core
   Sqlite dependency, only `Simulacrum.AI.Storage.Sqlite.dll` in `lib/`, no `Simulacrum.AI.*`/Design leakage,
   and a `.snupkg` present.
