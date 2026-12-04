# Symmetric store import/export with readable Markdown

## Summary

Use `ExportStoreAsync` / `ImportStoreAsync` for directory operations and `ExportConversationAsync` / `ImportConversationAsync` for individual files.

Backups preserve conversations, ordered messages, embedded attachments, original IDs, timestamps, flags, paths, and empty folders. Usage history and execution journals are excluded. Imports preserve identity, reject duplicates, and commit atomically.

## Phase 1 — Define the API and Markdown format

Add these required members to `IConversationStore` and implement them in `SqliteConversationStore`:

```csharp
Task ExportStoreAsync(
    string destinationPath,
    bool includeArchived,
    bool overwrite,
    CancellationToken cancellationToken = default);

Task ImportStoreAsync(
    string path,
    CancellationToken cancellationToken = default);
```

```csharp
Task ExportConversationAsync(
    Guid id,
    string filename,
    bool overwrite = false,
    CancellationToken cancellationToken = default);

Task<Guid> ImportConversationAsync(
    string filename,
    CancellationToken cancellationToken = default);
```

`ImportStoreAsync` returns completion only; single-file import returns the restored ID for convenient loading by an application.

- Implement an internal, provider-independent Markdown codec in `Simulacrum.AI`, accessible to the SQLite assembly.
- Adapt Chatterbox’s rendering and encoded-footer approach without depending on its presentation types or supporting its legacy export formats.
- The visible document contains an escaped single-line title, clear role headings, quoted user messages, ordinary Markdown responses, labelled reasoning, readable tool names/results, and attachment descriptions. Preserve message order and existing paragraphs, lists, tables, links, and code blocks.
- Render readable text for all message roles. Structured tool arguments/results and serialized content stay encoded; use a short descriptive placeholder when content has no readable representation.
- Keep all exporter-generated internal information in Base64-encoded UTF-8 JSON inside one trailing HTML comment: IDs, original store paths, flags, timestamps, additional properties, content discriminators, attachment bytes/storage references, correlation IDs, replay envelopes, and schema version.
- Use `<!-- simulacrum-conversation:<base64> -->` as the conversation marker. Its decoded version-1 payload preserves every `ConversationData` field and complete ordered `ChatMessage` data using `AIJsonUtilities.DefaultOptions`.
- Preserve opaque application metadata and SQLite’s existing durable content contract. Original message text is retained even when it contains technical-looking information.
- Keep generated sections and the footer outside message code fences; close unmatched fences in the display representation without changing the encoded original content.
- Import reads the encoded payload as authoritative. Unsupported versions throw `NotSupportedException`; malformed exports throw `FormatException`.

## Phase 2 — Implement directory and single-file export

- Read folders and selected conversations from one SQLite read transaction, using stable ordering and bounded batches rather than the listing API’s default 50-row limit.
- Export all folders, including empty folders. `includeArchived = false` excludes archived conversations while retaining the hierarchy.
- Place root conversations directly in the destination directory. Generate `<normalized-title>--<guid>.md`, using `conversation` for an empty title and limiting the title portion to 100 characters.
- Normalize generated filesystem segments using portable Windows-compatible rules: replace illegal characters with `_`, trim trailing spaces/dots, protect empty and reserved device names, and limit folder segments to 120 characters.
- Resolve sibling collisions, including case-only collisions, with a deterministic 12-character SHA-256 suffix derived from the original folder path. Reject any remaining collision before publishing files. Encoded metadata retains the exact original paths.
- Create missing directories and write `_simulacrum-store.md`. Its visible body is a brief readable description; its `simulacrum-store` encoded footer contains the version, original folders, conversation IDs, relative filenames, and checksums.
- Preflight existing target files, including the index. `overwrite = false` throws `IOException` and uses race-safe no-overwrite publication; `true` silently replaces matching files.
- Stage output, publish complete files using same-volume moves, and publish the index last. Checksums prevent importing a mixed backup after an interrupted export.
- Single-file export uses the exact supplied filename, creates its parent directory, and applies the same overwrite policy. Missing conversation IDs throw `KeyNotFoundException`.

## Phase 3 — Implement atomic import

- `ImportConversationAsync` restores the encoded conversation ID and original path and returns the ID.
- `ImportStoreAsync` uses the backup index when present, verifying all referenced files and checksums. Otherwise, recursively imports `.md` files in stable relative-path order; every file must be a valid Simulacrum export.
- Indexed imports ignore unlisted files, including stale exports from earlier runs. An empty directory without an index is a successful no-op.
- Validate the entire input before writes. Reject invalid canonical store paths, duplicate conversation/message IDs within the input, and IDs already present in the destination. Duplicate IDs throw `InvalidOperationException` with identifying context.
- Restore paths from metadata regardless of current file placement. Reuse existing folders, create missing ancestors, and restore indexed empty folders.
- Extract a transaction-aware insertion helper from `CreateAsync`; import should not call independently committing public methods or require a chat client.
- Commit conversations, folders, content, and FTS updates in one SQLite write transaction. Cancellation or any failure rolls back the complete import.
- Validate index-relative paths against the import root and prevent traversal through nested symlinks or junctions. Missing inputs retain standard filesystem exceptions.

## Phase 4 — Validate and prepare package delivery

Add focused codec and SQLite integration coverage for:

- Full export/import/reopen round trips, including metadata, message IDs/order, attachments, reasoning, tool content, and opaque properties.
- Readable Markdown fixtures covering all roles, multiline quotes, lists, tables, links, code fences, empty messages, and non-text content. Inspect representative documents in a standard Markdown renderer.
- Absence of generated internal fields and raw serialized payloads from the visible body; decoding the footer must recover them completely.
- Root/nested/empty folders, archive filtering, duplicate titles, reserved names, illegal characters, Unicode, and filesystem collisions.
- Both overwrite policies, repeated exports after rename/move/archive changes, stale-file exclusion, and consistent snapshots during concurrent mutations.
- Single-file and loose-directory imports, malformed/unsupported files, checksum failures, duplicate IDs, and cancellation after actual writes proving complete rollback.

Update in-repository store fakes, forwarding wrappers, and the package consumer. Add a packed-package backup/restore round trip, run the offline solution suites and package checks, and document the APIs and backup boundaries.

No database migration is required. These required interface members affect custom implementations; prepare both packages together with SQLite depending on the AI release containing the new API. Chatterbox adoption follows publication.
