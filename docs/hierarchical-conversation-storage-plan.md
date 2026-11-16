# Hierarchical conversation storage implementation plan

## Summary and agreed behavior

Add persistent folders addressed by absolute, case-sensitive paths. A conversation's `Path` identifies its containing folder; `Name` remains its title. New conversations default to `/`, with an optional creation path.

Missing destination folders and ancestors are created automatically. Support empty folders, subtree moves and renames, and recursive deletion by explicit opt-in. Folder operations use paths and atomic transactions without folder IDs or version tokens.

Public signature changes are permitted. Fold SQLite migrations into a fresh initial migration; existing development databases must be recreated.

## Phase 1 - Core contracts, paths, and conversation lifecycle

### Implementation

- Add `string Path { get; }` to `IConversation` and `Conversation`, and include `Path` in `ConversationMetadata` and `ConversationData`.
- New conversation construction accepts an optional path defaulting to `/`; rehydration receives the persisted path.
- Add `string path = "/"` immediately before the cancellation token in `CreateConversationAsync`. Validate before invoking the model and propagate through empty creation, first-turn creation, and rehydration.
- Introduce `ConversationPath` with a root constant and provider-independent validation. Require absolute canonical paths; reject relative paths, repeated/trailing separators, `.`/`..` segments, backslashes, and control characters. Preserve case, spaces, and Unicode without normalization.
- Extend `ConversationQuery` with nullable `Path` and `IncludeDescendants = false`. A null path retains all-folder querying; a specified path selects direct conversations, optionally including descendants.
- Extend `IConversationStore` with the following methods, each taking a final optional cancellation token:

| Method | Return type and behavior |
|---|---|
| `UpdatePathAsync(Guid id, string path, DateTimeOffset expectedUpdatedAt)` | `Task`; conditional conversation move. |
| `GetFoldersAsync(string path = "/", bool recursive = false)` | `Task<IReadOnlyList<string>>`; direct children or descendants, excluding the requested folder, sorted ascending. |
| `CreateFolderAsync(string path)` | `Task`; idempotent creation including ancestors. |
| `MoveFolderAsync(string sourcePath, string destinationPath)` | `Task`; move the entire subtree to its specified final path; also supports renaming. |
| `DeleteFolderAsync(string path, bool recursive = false)` | `Task`; empty-folder deletion or explicit recursive deletion. |

- Add `TryMoveAsync`, reusing the existing conversation mutation helpers' read-and-retry behavior.
- Update core test doubles and affected constructors/callers.

### Verifiable success criteria

- `AI.Tests` builds and all existing tests pass.
- New tests demonstrate root defaults, explicit-path creation, and exact path preservation through rehydration.
- Invalid creation paths fail before any model invocation or persistence.
- `TryMoveAsync` forwards the destination and current token, retries once after a conflict, and returns the existing `Ok`, `NotFound`, and `Conflict` results correctly.

## Phase 2 - SQLite persistence and folder operations

### Implementation

- Add `Folders` with a case-sensitive `Path` primary key and indexed `ParentPath` foreign key. Root is the only folder without a parent.
- Add required `Conversations.Path`, defaulting to `/`, referencing `Folders.Path` with restricted folder deletion. Add a `(Path, UpdatedAt)` index.
- Update all conversation projections and mappings. Apply folder filters consistently to listing and both search methods before sorting and paging.
- Match descendants using case-sensitive equality and separator-bounded prefixes. Avoid SQLite's default case-insensitive `LIKE`.
- Use non-deferred SQLite write transactions, enlisted with EF Core, before checking mutable state.
- Conversation creation/moves create destination ancestors in the same transaction. Moves enforce the existing optimistic concurrency contract and strictly advance `UpdatedAt`, including same-path writes.
- Subtree moves create destination folders parent-first, update conversation paths and tokens, then remove source folders child-first. Preserve conversation IDs, titles, flags, messages, and usage records.
- Recursive deletion deletes conversations first, allowing message/content cascades and FTS cleanup, then deletes folders child-first. Usage history remains.
- Enforce these operation rules:
  - Root always exists; creating it is a no-op; moving or deleting it is rejected.
  - Folder creation is idempotent; folders remain after becoming empty.
  - Moves reject missing sources, existing destinations, and destinations inside the source subtree. Same-path moves of existing folders are no-ops.
  - Missing listing paths return empty lists.
  - Missing mutation sources throw `KeyNotFoundException`; invalid paths throw `ArgumentException`; collisions and nonempty deletion throw `InvalidOperationException`.
- Replace both migrations with one initial migration, preserving publisher defaults/indexes and all FTS tables/triggers. Regenerate the designer and snapshot.
- Replace the historical publisher-upgrade test with fresh-schema coverage.

### Verifiable success criteria

- Fresh initialization applies exactly one migration, seeds exactly one root folder, and reports no pending model changes.
- Reopening a database preserves conversation paths and empty folders.
- Tests verify ancestor creation, idempotent creation, direct/recursive listing, subtree rename/move, and persistent empty source parents.
- Exact and recursive conversation filters work across listing and both searches with existing flag, sort, and paging behavior.
- Boundary tests distinguish `/a` from `/ab` and `/A`, and handle Unicode and wildcard characters literally.
- Failed conversation moves leave no destination folders behind. Failed folder operations leave the original subtree unchanged.
- Every moved conversation receives a strictly newer concurrency token under a frozen clock.
- Recursive deletion removes subtree conversations, messages, content, and search results while preserving usage records.
- SQLite foreign-key checks report no violations, and the complete storage test suite passes.

### Phase 2 verification - completed 2026-11-16

All Phase 2 success criteria are verified by the following automated coverage in `Storage.Sqlite.Tests`:

| Criterion | Verification |
|---|---|
| Single fresh migration, exactly one root, no pending model changes | `FreshSchemaTests.Initialization_AppliesOneMigrationAndSeedsExactlyOneRoot` also checks publisher defaults/indexes, the path default/index, and all five FTS triggers. |
| Paths and empty folders survive reopening | `Reopening_PreservesExactPathsAndEmptyFolders` and `EmptySubtreeMove_PreservesEmptySourceParentsAcrossReopening`. |
| Ancestors, idempotence, listing, subtree moves/renames, empty source parents | `Folders_CreateAncestorsIdempotentlyAndListDirectOrRecursiveChildren`, `SubtreeMoveAndRename_PreserveDataEmptyFoldersAndSourceParents`, `EmptySubtreeMove_PreservesEmptySourceParentsAcrossReopening`, and `FolderRules_RejectRootsMissingSourcesCollisionsAndNonemptyDeletion`. |
| Folder filters combine with flags, sorting, and paging in all three query methods | `FolderFilters_AreExactRecursiveCaseSensitiveAndLiteral` and `FolderFilters_CombineWithAllFlagsSortsAndPaging` run against listing, literal search, and raw search. |
| Case, separator boundaries, Unicode, and literal wildcards | The query coverage above, `SubtreeOperations_UseLiteralCaseSensitiveBoundaries`, `FolderRename_CanChangeOnlyCase`, and `FolderListing_UsesOrdinalOrderingIncludingSupplementaryUnicode`. |
| Failures roll back destination folders and preserve source subtrees | `FailedConversationMovesAndCreation_LeaveNoDestinationAncestors` and `FailedFolderWrites_RollBackTheEntireSubtree` include injected failures after writes begin. |
| Strictly newer tokens under a frozen clock | `ConversationMove_CreatesAncestorsRetainsEmptySourceAndAlwaysAdvancesToken` includes same-path writes; `SubtreeMoveAndRename_PreserveDataEmptyFoldersAndSourceParents` checks every conversation after two moves and rejects old tokens. |
| Recursive deletion cleans up conversations, messages, content, and FTS while retaining usage | `RecursiveDeletion_CascadesContentAndFtsButPreservesUsageHistory` checks both searches and underlying row counts. |
| Foreign-key integrity and complete storage suite | `Schema_EnforcesFolderReferencesAndRootParentRule` and `PRAGMA foreign_key_check` assertions throughout the folder tests; all 65 SQLite tests pass. |

Additional regression checks: all 79 `AI.Tests` pass; `dotnet build Simulacrum.slnx --no-restore` succeeds with no warnings or errors. The two historical migrations have been replaced by one regenerated initial migration. Existing development databases must be recreated, as agreed in the summary.

## Phase 3 - Integration, concurrency, documentation, and acceptance

### Implementation

- Extend end-to-end service tests for empty and first-turn creation in nested folders, continuation after moves, streaming, and background naming.
- Verify that loaded domain objects retain snapshot paths until reloaded; continuing or naming a conversation preserves its current stored location.
- Test concurrent operations through two store instances sharing one database: ancestor creation, conversation moves versus metadata edits, folder moves versus appends, and recursive deletion versus creation.
- Update the conversation and SQLite guides with path rules, querying examples, folder operations, concurrency behavior, and migration reset instructions.
- Document public API changes and update affected positional calls without compatibility overloads.

### Verifiable success criteria

- End-to-end tests create directly in nested folders, reopen and continue conversations, and preserve their paths through naming and streaming.
- Concurrent tests produce valid serialized outcomes: no duplicate folders, dangling references, partial subtrees, lost messages, or stale-token writes.
- Cancellation before transaction commit rolls back folder and conversation changes.
- Documentation examples use the final API signatures and explicitly describe recursive deletion and development database recreation.
- `dotnet build Simulacrum.slnx` succeeds.
- Both `AI.Tests` and `Storage.Sqlite.Tests` pass with all new coverage. Existing baselines are 50 AI tests and 36 SQLite tests.
- Initialization never silently deletes an existing database.
