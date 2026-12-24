# Related project: DocFinder

This comparison is based on the [public DocFinder repository](https://github.com/filippostanghellini/DocFinder) and its [README](https://github.com/filippostanghellini/DocFinder/blob/main/README.md) reviewed on 2026-12-23. It describes stated project features, not independent verification of its binaries.

## Similarities

- Both projects keep indexing and search local by default.
- Both use SQLite and local embeddings for semantic retrieval.
- Both watch folders and aim to keep their indexes current.
- Both provide a desktop application and an optional web mode.

## Product differences

| Area | Findlume | DocFinder (as described by its README) |
|---|---|---|
| Primary direction | Windows-native WPF and Blazor Hybrid, with an optional ASP.NET web host | Cross-platform Python desktop app plus an optional web interface |
| Search | Filename catalogue, FTS5, E5 vectors and hybrid Reciprocal Rank Fusion | Semantic search with multilingual cross-encoder reranking |
| Desktop integration | Windows tray, global shortcut, Explorer actions and system-wide indexing are target requirements | Cross-platform app and an experimental global shortcut are described |
| Document scope | Current preview handles text, Markdown, C# and text-layer PDFs; broad drive coverage is still incomplete | README lists office formats, email, source code, media and more |
| Advanced features | RAG, OCR and plugins are outside current milestones | README describes local OCR, cited chat, tags, collections, favorites, notes and external local-server model options |
| License | Apache-2.0 | AGPL-3.0 in the current repository |

## What Findlume should learn from the comparison

1. Make ingestion coverage an explicit matrix: metadata-only versus extracted text, supported extensions, limits, and failure states.
2. Treat model availability, indexing progress, and incomplete semantic coverage as visible product states.
3. Keep document viewers and source locators tied to verifiable page or line references.
4. Defer OCR, RAG, external model servers, and broad format support until the Windows indexing and installer milestones are reliable.

DocFinder source code and assets have not been copied. Its [AGPL-3.0 license](https://github.com/filippostanghellini/DocFinder/blob/main/LICENSE) is a separate project choice and does not change Findlume's Apache-2.0 license.
