# Findlume architecture

## Hosts

`Findlume.Core` owns SQLite migrations, scanning, extraction, keyword and vector retrieval. `Findlume.UI` is the shared Razor Class Library. `Findlume.Desktop` is a Windows-only WPF process that hosts the RCL with `BlazorWebView`, owns the per-user app paths and starts the index coordinator. It does not host Kestrel or use a loopback URL. `Findlume.Web` remains an optional separately started host. The web and desktop data directories are separate.

The desktop uses one `Engine` instance for one SQLite profile. A named mutex scoped to the current Windows session prevents a second desktop process. The Generic Host owns the background indexing service. FileSystemWatcher file create/change/delete/rename notifications are debounced and persisted as source-relative file jobs; rename queues both old and new paths. A background pump retries failed paths with increasing delays and schedules a source reconciliation after repeated failure. Directory changes, watcher buffer overflow, startup and the five-minute timer still trigger a full source reconciliation so missed events can be recovered.

## SQLite data

Schema version 8 adds the total content-file count to persisted index jobs, so the desktop can show determinate scan progress. Schema version 7 added `file_changes`, a persistent queue keyed by source and relative path with retry count, next eligible time and last error code. This lets file events survive an app restart and coalesces repeated events for the same path. Schema version 6 added `entries`, a persistent source/path catalogue with file or directory type, extension, size and timestamp. This table is independent of `docs` and `chunks`; filename mode can return a metadata-only hit with no text passage. `docs`, `chunks` and FTS5 hold extracted text. Optional E5 vectors remain associated with the document model revision and dimension. Root removal deletes both document and catalogue rows for that source.

## Vector storage and search cost

Each passage stores its E5 vector as a SQLite BLOB of 384 float32 values (1,536 bytes), with model revision and dimension on the chunk row. Semantic queries currently score every compatible vector with a dot product; there is no approximate-nearest-neighbor index. While scanning, the query keeps only the best three passage scores per document before selecting at most 500 dense candidates. This limits score-list memory to document count, but score time remains linear in indexed passages. When E5 is unavailable, newly indexed passages have no vector and hybrid search falls back to FTS keyword search. Float16 or int8 storage could shrink the BLOB, but should be tested for multilingual recall before a schema migration; ANN is the next scale option when measurements show full scans are too slow.

The current desktop setup stores selected roots, one per line, in `%LOCALAPPDATA%\Findlume\Settings\desktop-roots.txt`. The first-run folder picker and Sources panel support multiple folders. The same panel controls content extensions and indexing limits, stored in `index-policy.json`. Applying source settings updates the live Engine, adds or removes FileSystemWatchers and queues scans for new or changed sources without restarting. Removing a source deletes only its index rows and never deletes source files. A legacy single-root setting is migrated. The index is `%LOCALAPPDATA%\Findlume\Data\findlume.db`. An optional local E5 or answer-model installation belongs under `%LOCALAPPDATA%\Findlume\Models`. The desktop does not silently download a model.

## Indexing policy

The default policy extracts `.md`, `.txt`, `.pdf`, `.cs`, `.docx`, `.pptx` and `.xlsx` content. Word, PowerPoint and Excel text carries paragraph, slide and worksheet/row locators. Filename and metadata catalogue entries remain available for other extensions. Defaults cap a content file at 16 MiB, a scan at 25,000 content files per source, metadata at 100,000 entries per source scan, and traversal at 32 directory levels. User settings have bounded ranges: 1–64 MiB per file, 100–100,000 content files, 1,000–500,000 metadata entries and 1–48 levels.

If the content or metadata count cap or depth limit stops a scan, the job is marked partial. Findlume preserves unseen existing rows rather than deleting them based on an incomplete traversal. Filesystem enumeration order can vary; increasing the configured cap is needed to expand coverage beyond a previous cap. These controls limit work but do not make a whole-drive scan safe by themselves. A drive wizard still needs volume-aware exclusions, free-space and runtime estimates, and user-facing scope review.

## Windows boundary

WPF owns native lifecycle and tray behavior. `IFileActions` receives a hit, resolves it again against the configured root and checks the current path before opening, revealing or copying it. Executables, scripts, installers and shortcuts are only revealed in Explorer. The global shortcut defaults to Ctrl+Alt+Space and can be changed from the tray menu; its text is stored in the user's Findlume settings directory.

## Current limits

The RCL shares the existing search service and result presentation. Filename mode uses the metadata catalogue; keyword and semantic modes use extracted documents. The all-fixed-drive selection action, volume identity, cloud placeholder protection, richer persisted job phases and clean-machine installer acceptance remain incomplete. See `STATUS.md` for evidence.

## Retrieval and future RAG

The desktop has optional CPU-only RAG with a user-selected local GGUF model. It uses hybrid retrieval and caps context at 8,000 characters. If the model returns absent or out-of-range citation numbers, Findlume shows up to three retrieved excerpts with verified source locators instead of an empty answer. Citation-number checking does not prove that a valid citation supports every generated claim. See `RAG-ROADMAP.md`.
