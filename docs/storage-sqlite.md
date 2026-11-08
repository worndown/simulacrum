# Simulacrum.AI.Storage.Sqlite

`Simulacrum.AI.Storage.Sqlite` is the optional SQLite + Entity Framework Core persistence package for Simulacrum.AI conversations.

- Implements `IConversationStore`
- Registers `IConversationService` through `AddSqliteConversations(...)`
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

SqliteConversationStore store = await SqliteConversationStoreFactory.CreateAsync("chats.db");
```

The DI store migrates the schema on first use; `CreateAsync` initializes it before returning. Initialization also enables WAL journaling. See the [conversation guide](conversations.md) for creating, continuing, streaming, and querying conversations.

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

- conversation metadata
- ordered messages and their content parts
- append-only usage records
- an FTS5 virtual table used for title and message-text search

Each `AIContent` part is stored as its own row with a type discriminator and JSON payload. Plain text parts also keep extracted text for search. Provider runtime state held in `RawRepresentation` is not persisted.

Timestamps are stored as fixed-width UTC ISO-8601 text so they sort chronologically and can serve as exact optimistic-concurrency tokens.

## Search And Concurrency

`SearchAsync(...)` treats input as a literal phrase by quoting and escaping it for SQLite FTS5. `SearchRawAsync(...)` accepts a raw FTS5 expression for advanced callers and throws `ArgumentException` for malformed expressions.

The store follows the `IConversationStore` concurrency contract exactly:

- metadata writes use `UpdatedAt` as the optimistic-concurrency token
- appends use the expected next message order index as the token
- successful metadata writes always advance `UpdatedAt` to a strictly greater value

This is what makes background auto-titling and user-driven mutations safe to run concurrently without silently losing writes.

## Lifetime And DI

`AddSqliteConversations(...)` registers a pooled `IDbContextFactory<ConversationDbContext>` and a singleton `IConversationStore`, then calls `AddConversations()` to register the scoped service and context builder. Supply logging and an `IChatClient` for each conversation turn. The store creates a short-lived `DbContext` per operation, which is safe for normal request flow and for background scopes created by `ConversationService`.

## Packaging And Versioning

`Simulacrum.AI` and `Simulacrum.AI.Storage.Sqlite` publish separately and version independently.

- `publish-simulacrum-ai.yml` publishes the main package
- `publish-simulacrum-ai-storage-sqlite.yml` publishes the storage package
- `StoragePackageVersion` controls the storage package version at pack time
- `SimulacrumAiVersion` controls the minimum emitted dependency on `Simulacrum.AI`

That lets the storage package rev independently while still expressing which core package version it requires.
In the generated nuspec, a dependency version like `1.3.1` is already a NuGet lower bound, effectively
`[1.3.1,)`, not an exact pin. Consumers therefore do not need a new `Simulacrum.AI.Storage.Sqlite` release
just to permit newer `Simulacrum.AI` versions. The practical caveat is restore behavior: with
`PackageReference`, NuGet typically resolves the lowest applicable version unless the consumer or another
dependency asks for a higher one, so this does not make consumers auto-upgrade to the latest core package.

## Migrations

The publisher migration adds `UsageRecords.Publisher` and its query index. Existing
usage rows retain their original data and receive `"unknown"`; historical developers
are not inferred from provider names. Store initialization applies this migration
automatically.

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
- listing, sorting, paging, and search
- usage-record queries
- end-to-end `ConversationService` flows over the real SQLite store
