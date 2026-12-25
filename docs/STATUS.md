# Engineering status

This status describes the working tree on `feat/findlume-windows-hybrid` as of 2026-12-24. It is not a release claim. The desktop is a buildable implementation preview, not an accepted v0.2 beta. No personal drives were scanned.

## Desktop milestones

| ID | State | Evidence and remaining work |
|---|---|---|
| WIN-01 | partial | Added `Findlume.UI` RCL with a host-neutral search component and CSS. Web and desktop reference it. Engine/service extraction remains incomplete; the web host still owns its existing Worker. |
| WIN-02 | partial | Added real WPF `WinExe` targeting .NET 10 Windows, `BlazorWebView`, local host page and DI. Release solution build, self-contained publish and an interactive run on Windows were verified. The app returned the synthetic invoice at PDF page 2. Clean-machine and installer asset checks remain. |
| WIN-03 | partial | Desktop starts a Generic Host, stores settings/database under `%LOCALAPPDATA%\Findlume`, and uses a session-scoped mutex plus activation event. First launch selects one or more folders; a Windows interactive check confirmed the hidden first window is restored after duplicate launch. Durable lifecycle and recovery tests remain. |
| WIN-04 | partial | Schema v8 has a metadata `entries` catalogue, persistent per-file change queue and persisted scan totals. Filename search returns hits without passages. The desktop supports multiple explicit folder roots and persists them across restart. An all-fixed-drive action, volume identity and complete source-generation handling are absent. |
| WIN-05 | partial | Text, PDF, DOCX, PPTX and XLSX extraction, FTS5, E5 and hybrid engine are present. Office locators identify Word paragraphs, PowerPoint slides and Excel sheet rows. Content extensions and file/count/depth caps are configurable; incomplete scans preserve unseen rows. 23 unit cases pass; WPF semantic-mode interaction was not tested. |
| WIN-06 | partial | Shared UI has filters, preview, filename/content results, keyboard-focus styling and native open/reveal/copy actions that re-resolve path segments and reject reparse points. Interactive WPF search and Explorer reveal were observed against the synthetic demo. Long-path behavior and broader accessibility checks remain. |
| WIN-07 | partial | First-run native folder picker supports explicit multi-folder selection; the Sources panel applies added/removed roots and policy changes to the live Engine, updates watchers and queues affected sources without restart. The three-profile wizard, Known Folders and all ready fixed drives are missing. |
| WIN-08 | partial | Scanner rejects reparse points, excluded names and inaccessible catalog branches; failed or capped snapshots do not prune unseen metadata. Cloud placeholder checks, full-drive exclusion policy, volume identity and race-resistant native validation are incomplete. |
| WIN-09 | partial | Desktop coordinator uses a bounded channel, persisted job snapshots and a SQLite-backed per-file watcher queue with debounce, restart recovery and exponential retry. File create/change/delete/rename events target file jobs; directory changes, overflow, startup and periodic polling reconcile the root. Configurable size/count/depth limits bound routine scope. CPU/disk/RAM are measured on one synthetic workload but not enforced as hard budgets. |
| WIN-10 | partial | System tray, close-to-tray, explicit exit, pause/resume, configurable global shortcut and a tray checkbox for per-user Windows autostart are implemented. Duplicate launch activates the existing window. Restoration of previous foreground focus is missing; shortcut registration/configuration and autostart were not changed during validation to avoid changing the user's settings. |
| WIN-11 | partial | Self-contained `win-x64` publish and `artifacts/installer/Findlume-Setup.exe` build succeeded. The current package passed silent install and uninstall in isolated `artifacts/test-live-source-install-final`. Clean-machine WebView2 prerequisite and version-upgrade tests remain. |
| WIN-12 | partial | README, SECURITY, ARCHITECTURE and this status distinguish implemented behavior from gaps. Windows CI includes desktop build/publish; Linux CI builds the platform-neutral host projects separately. Clean-machine install, full drive wizard, model-offline runtime and complete acceptance remain. |

### Desktop verification

- `dotnet build -c Release`: passed on Windows; NU1507 warnings reflect the machine's nuget.org and OEIF_Nuget sources.
- `dotnet test tests/Findlume.Tests/Findlume.Tests.csproj -c Release --artifacts-path artifacts/build-live-sources`: 24/24 passed, including Office extraction, citation bounds and retrieved-excerpt fallback, persisted file queue resumption, progress totals and runtime source add/remove.
- A previous `FINDLUME_TEST_MODEL=<local models folder>` test run passed 14/14 cases with real local E5 inference; current 21-case run used the default test configuration.
- `dotnet publish src/Findlume.Desktop -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64`: passed.
- Native Windows run used an isolated test profile and only `samples/demo`. Blazor Hybrid rendered locally, `Invoice` returned `Invoice.pdf` at page 2, and Explorer reveal opened the synthetic demo folder. The WebView2 Runtime was available on the test machine. Hotkey behavior, tray lifecycle, installer, upgrade and clean-machine startup were not accepted.
- Duplicate-launch check: the first isolated app instance was hidden to the tray; a second process exited successfully and the first window returned. This verifies activation signaling on this workstation, not every Windows session or desktop state.
- Multi-root check: a separate profile selected `samples/demo` and an isolated synthetic folder. Both roots appeared in Sources, indexed, and an interactive query found the expected text in the second root. The folder-management dialog showed both paths. No personal folder was selected.
- `artifacts/installer/Findlume-Setup.exe`: latest package built with Inno Setup 6.7.3 on 2026-12-24 (76,869,161 bytes; SHA-256 `8FE14625BA0D11DA5A40350ECE20D4BEB9455953F1F101AAB0C4023059027C23`). This build passed publish and installer compilation; this new package has not been installed over the active desktop process. Earlier package builds passed isolated silent install and uninstall. Clean-machine WebView2 prerequisite and version-upgrade tests remain.
- No private user folders or drives were scanned. The local test profile is under ignored `artifacts/test-profile`.

### Follow-up implementation evidence

- Schema v8 stores watcher jobs by source and relative path and persists scan totals. Repeated events for one path coalesce; the 500 ms debounce and retry schedule are persisted. File events call single-file reconciliation, while directory changes and overflow trigger a full source reconciliation. The automated test reconstructs the Engine after queuing a change and confirms the queued path is processed.
- Office test data is generated in memory with Open XML SDK; DOCX and XLSX are indexed and returned by keyword search with `P<n>` and worksheet/row locators. PPTX extraction is implemented and builds; a dedicated slide extraction test is still open.
- `benchmarks/resource-profile.json` records one isolated 250-file synthetic run: 24.59 s indexing wall time, 48 s process CPU, 22.68/77.53 ms query p50/p95, 880.3 MiB peak working set and 3.38 MiB SQLite data on Windows 11 / .NET 10. This profile includes E5 model loading and does not establish a hard resource budget.
- The desktop has optional local GGUF RAG with bounded context, visible retrieved sources and citation-number validation. Qwen3 0.6B Q4_0 was installed under `%LOCALAPPDATA%\Findlume\Models`; the official 428,970,080-byte file matched SHA-256 `da2572f16c06133561ce56accaa822216f2391ef4d37fba427801cd6736417d4`. CPU inference loaded successfully in about 2.52 s but returned invalid citations for the synthetic fact. Findlume now falls back to the retrieved excerpts and their known source locators. This is a lightweight smoke model, not quality evidence. The test model is not included in the repository or installer.
- Desktop progress now shows checked/total content files with live UI refresh; the count after a query is labelled “results” so it is distinct from index size. The component was compiled and the core progress totals are tested; the already-running user process was left untouched, so this updated UI has not been manually observed until the app is restarted.
- Source management now reconfigures the live Engine and watcher set, clears removed-source index rows and immediately queues new or policy-changed sources after any current Engine scan completes. Runtime collection reconfiguration has a synthetic regression test; desktop dialog-to-indexer interaction still needs manual verification after the user closes the current process and launches this build.

## Milestones

| ID | State | Evidence and remaining work |
|---|---|---|
| FL-001 | done | Apache-2.0 retained; .NET 10 solution, package pins, ignore rules, Docker files, and Linux/Windows CI are present. CI files have not been run on GitHub. |
| FL-002 | partial | Core has collection, section, search, result, extractor, embedding, scan, and job contracts. Extractor/embedding calls are synchronous and not every contract carries cancellation. |
| FL-003 | partial | SQLite `user_version` migrations 1–7 preserve preview schema, reject newer schemas, and cover transaction rollback. WAL, foreign keys, busy timeout, per-document replacement transactions, vector model/dimension metadata, catalogue and persisted file event queue are present. Backup/restore and migration rollback from every intermediate version still need broader coverage. |
| FL-004 | partial | Explicit configured roots, segment checks, reparse-point rejection, exclusions before recursion, and unavailable-root preservation have regression tests. Filesystem replacement races cannot be eliminated by these checks. |
| FL-005 | partial | UTF-8/BOM text, Markdown, DOCX, PPTX, XLSX and PDF extraction retain line, paragraph, slide, sheet/row and page locators. Invalid encodings and parser failures are isolated. Heading structure is not exposed as separate metadata. |
| FL-006 | partial | Hash reconciliation detects create, modify, rename, and delete; a watcher and five-minute scan provide recovery. Watcher overflow and inaccessible-directory paths need more OS-specific tests. |
| FL-007 | partial | E5 input uses tokenizer-aware 480-token passages with overlap. Non-model chunking is still character based, and code is not parsed into symbols. |
| FL-008 | done | Parameterized FTS5, controlled token/identifier handling, collection/type filters before candidate ranking, and deterministic ties. Covered by FTS5, PDF identifier, and collection tests. |
| FL-009 | partial | CLI supports help, status, collections, index, search, JSON output, and input validation. Host-unavailable behavior is clear. Timeout behavior and a complete option/exit-code matrix are not automated. |
| FL-010 | partial | PdfPig indexes text by one-based page; the demo invoice returns page 2. Scanned/empty, encrypted, corrupt, and over-limit PDFs still need distinct tested states and errors. |
| FL-011 | partial | Pinned E5-small weights and tokenizer are checksum-verified; real Windows CPU ONNX inference, 384-dimensional outputs, and long-text splitting pass. Linux/macOS model inference has not been run. |
| FL-012 | partial | Vectors store model revision and dimension and are excluded when incompatible. A model change does not interrupt FTS, but full re-embedding progress and partial coverage need stronger reporting. |
| FL-013 | partial | Keyword, semantic, hybrid, RRF, document grouping, and exact PDF identifier cases work. Candidate lists cap each document at three passages before ranking, with a large-document regression test. There is no semantic relevance threshold, so semantic and hybrid return weak nearest neighbors for no-hit questions. |
| FL-014 | partial | Interactive Blazor search, filters, preview, progress, keyboard-operable controls, and a 390 px overflow check work in a browser. Original-file navigation and broader accessibility checks are absent. |
| FL-015 | partial | `/api/v1` search, collections, status, jobs, passages, health routes, validation, and cancellation are present. OpenAPI, versioned schema documents, body limits, and systematic timeout tests are absent. |
| FL-016 | partial | File watcher events coalesce into persisted source-relative path jobs; startup and periodic reconciliation catch missed changes. A unit test verifies that a pending file update survives Engine recreation. Temporary root loss preserves rows. Directory events and overflow still reconcile the full source; OS-level event races need more testing. |
| FL-017 | partial | Bounded in-memory source queue plus persisted scan state and SQLite per-file queue support restart resumption. File events debounce for 500 ms and use increasing retry delays before source reconciliation. Per-file error details in UI, queue backpressure and Windows overflow testing remain incomplete. |
| FL-018 | partial | Multiple configured collections, collection/type filters, preview, and index-only removal when configuration changes are supported. Enrollment/removal controls are host configuration only; reset/export UI is absent. Stop the host and back up the complete data directory, including WAL files. |
| FL-019 | partial | Read-only stdio MCP exposes all four tools through the same HTTP host; smoke covers initialize/list/call. Cross-collection direct-ID denial and hostile-client limits need dedicated protocol tests. |
| FL-020 | partial | Native host binds to loopback; host/origin and fetch-site checks run; Compose publishes loopback only. The static custom header is not authentication. Local processes remain trusted, and container peer exposure and CSRF/host validation need security review. |
| FL-021 | partial | Dockerfile, Compose, PowerShell/Linux install and model instructions exist. `dotnet publish` passed on Windows. Docker Engine was unavailable, so image build/start, persistence, health checks, and non-root file access were not verified. |
| FL-022 | partial | `scripts/evaluate.py` runs 101 synthetic documents against 50 separately labelled queries and emits JSON/CSV. A measured Windows CPU baseline is checked in. Peak RAM, Linux results, larger corpora, independent external review of labels, and repeated-run variance are absent. |
| FL-023 | partial | Changelog and release-candidate checklist now record the local result and blockers. No tag, upload, GitHub release, or clean Linux/Docker install has been performed. |

## Current evaluation snapshot

`benchmarks/latest-results.json` records a single Windows 11 / .NET 10 CPU run with the pinned E5 model, 101 generated documents, and 102 passages. The 40 positive questions and 10 no-hit questions are in `benchmarks/queries.json`.

| Mode | Recall@10 | MRR@10 | nDCG@10 | No-hit accuracy | P50 / P95 ms |
|---|---:|---:|---:|---:|---:|
| Keyword | 0.800 | 0.729 | 0.747 | 1.000 | 4.37 / 26.03 |
| Hybrid | 0.875 | 0.815 | 0.830 | 0.000 | 14.20 / 36.78 |
| Semantic | 0.950 | 0.879 | 0.897 | 0.000 | 13.13 / 36.09 |

These are measured on a small synthetic corpus, not evidence that one mode is generally superior. Semantic and hybrid currently return nearest neighbors for all no-hit labels. RSS was not measured. Run-to-run latency varies.
