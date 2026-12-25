# Changelog

## Unreleased

- Add DOCX, PPTX and XLSX text extraction with paragraph, slide and worksheet/row source locators; non-content file types remain searchable by metadata.
- Add schema-v7 persisted file watcher jobs with per-path coalescing, debounce, retry scheduling and restart recovery. Directory changes and watcher overflow still fall back to source reconciliation.
- Add optional desktop-only CPU GGUF RAG, bounded local context and citations tied to retrieved passages. Fall back to the retrieved excerpts when citation numbers are missing or invalid; model answer quality remains under evaluation.
- Keep semantic score memory to the best three passages per document during the exact vector scan; document float32 BLOB storage and linear scan cost.
- Add a synthetic resource profile and record one 250-file E5 indexing/search run; this is a measured observation, not an enforced system resource ceiling.
- Rebuild the self-contained Windows installer and pass isolated silent install/uninstall checks.
- Add live desktop indexing progress with current/total content files and rename the search result count to “results” to distinguish it from the index size.
- Upgrade SQLite job records to schema v8 to persist the known scan total.
- Configure a checksum-verified local Qwen3 0.6B Q4_0 smoke model; record that its first synthetic RAG answer failed citation validation.
- Apply folder and indexing-policy changes to the live desktop Engine, watcher set and scan queue without requiring an app restart.
- Verify runtime add/remove behavior with synthetic sources and remove source entries from SQLite immediately when a source is removed.
- Add configurable content extensions and bounded file, catalogue, count and traversal limits for selected desktop folders. Partial scans preserve unseen existing index entries and report skipped/partial status.
- Document local RAG behavior, evidence limits, performance results and remaining Windows validation.

- Added a WPF and Blazor Hybrid desktop host with a shared Razor search library, local in-process services, a per-user data path, tray controls and a global shortcut.
- Added tray-controlled per-user Windows autostart, configurable global shortcut and activation of the existing window when a second process launches.
- Built a self-contained Windows setup package and verified installation, launch, synthetic search and uninstall in an isolated workspace folder.
- Added multi-folder desktop onboarding and source management, a persistent SQLite metadata catalogue, and filename-only search for folders or files without text passages.
- Added configurable content-extension selection and bounded file-size, file-count, metadata-count and depth limits; incomplete scans preserve unseen index rows and report partial status.
- Added synthetic regression coverage for metadata-only ZIP, empty-file and directory search, plus a self-contained Windows publish and Inno Setup build definition.
- Desktop installer clean-machine acceptance, all-fixed-drive onboarding and volume/cloud protections remain incomplete.
- Integrated the v0.2 preview into the repository root while preserving the original Apache-2.0 license.
- Added SQLite schema migrations through version 7, including persisted partial-scan, skipped-item and file-change queue state.
- Hardened collection traversal and added regression coverage for root loss, path exclusions, cross-collection reads, identifier queries, migration rollback, and legacy databases.
- Added tokenizer-aware E5 passage splitting and verified real local ONNX inference with the pinned checksums.
- Added a 101-document, 50-query synthetic retrieval evaluation and recorded one Windows baseline.
- Tightened CLI option validation and documented milestone status and release blockers.
