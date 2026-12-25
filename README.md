# Findlume

Local file and document search for .NET 10. The primary Windows application is a WPF and Blazor Hybrid desktop host. It runs the search engine directly in the process and does not start the web host. The separately started web application, CLI and read-only MCP bridge remain available for local development and self-hosted use.

## Windows desktop preview

The desktop host is under active development. Build and launch it from Windows with the .NET 10 SDK:

```powershell
dotnet restore
dotnet build -c Release
dotnet run --project src/Findlume.Desktop -c Release --no-build
```

On first launch, choose one or more folders in the native Windows picker. No scan starts until folders are selected. The source list and content policy are stored under `%LOCALAPPDATA%\Findlume\Settings`; the database is stored under `%LOCALAPPDATA%\Findlume\Data` and an optional model under `%LOCALAPPDATA%\Findlume\Models`. Add or remove folders and adjust content extensions and bounded scan limits from the desktop Sources panel; changes apply immediately and newly added or changed sources are queued for indexing. The default content types are `.txt`, `.md`, `.cs` and text-layer `.pdf`. Filename metadata is still indexed for other extensions. The system tray, configurable global shortcut, pause and resume controls are present.

The current build shows live scan progress with checked/total content files and refreshes the UI while indexing. The search result count is labelled as results, separately from indexing progress. It does not yet provide the complete first-run profile wizard or an all-fixed-drives selection action. Multiple explicitly selected folders and bounded content indexing are supported. Whole-drive consent, volume-aware exclusions and clean-machine installer acceptance remain. Optional per-user autostart and global shortcut configuration are available from the system tray. See [desktop status](docs/STATUS.md) before treating this as a beta release. To build the self-contained publish folder and (when Inno Setup 6 is installed) setup executable, run `./scripts/build-installer.ps1`.

## Update the installed Windows app

The preview does not have an in-app updater. From this checkout, update the source to the commit you want, then build a fresh setup package:

```powershell
git pull --ff-only
dotnet test tests/Findlume.Tests/Findlume.Tests.csproj -c Release
./scripts/build-installer.ps1
```

Exit Findlume completely from its tray menu, run `artifacts/installer/Findlume-Setup.exe`, and launch Findlume from the Start menu. The installer uses a separate build-artifacts directory so an open app does not lock the build output; close it before installing the replacement.

Default content extraction covers `.txt`, `.md`, `.cs`, text-layer `.pdf`, `.docx`, `.pptx` and `.xlsx`. Word passages have paragraph locators, PowerPoint passages have slide locators, and spreadsheet passages identify worksheet and row. Other extensions still receive filename metadata only. The Sources content policy can be narrowed or extended within the supported types; current scan limits include 16 MiB per file, 25,000 content files, 100,000 catalog entries and depth 32. See [resource measurements](benchmarks/resource-profile.json) and [the benchmark method](benchmarks/README.md).

DocFinder is a related local-first semantic search project. Findlume's comparison and product gaps are documented in [the project comparison](docs/PRODUCT-COMPARISON.md); no DocFinder source code is used.

The desktop can optionally answer questions using a user-selected local GGUF model. It retrieves passages locally, sends them only to the local CPU model, and shows the source files and locators. Answers with missing or out-of-range citations fall back to the retrieved excerpts with their known locators. This is an early feature: citation presence does not establish that the evidence supports every model-generated claim, and the tested small model did not pass the answer-quality smoke case. See [local RAG details and limitations](docs/RAG-ROADMAP.md).

The optional webhost demo is documented below and is not required by the desktop application.

## Run the demo

From the repository root with the .NET 10 SDK installed:

```sh
dotnet restore
dotnet build
dotnet test --no-build
dotnet run --project src/Findlume.Web --no-build
```

Open **http://127.0.0.1:5187**. The first run indexes the four synthetic files in `samples/demo`. Try `remote work` or `invoice`. Check Collections for indexing progress. Keyword and file-name search work without any model. Hybrid explicitly falls back to keyword when E5 is missing. Semantic-only queries require the model.

PowerShell start commands from a fresh checkout:

```powershell
dotnet restore
dotnet build -c Release
dotnet run --project src/Findlume.Web -c Release --no-build
```

With the optional local model installed, these three queries exercise the intended paths:

```powershell
dotnet run --project src/Findlume.Cli -c Release --no-build -- search "Arbeit von zu Hause" --mode hybrid --collection demo
dotnet run --project src/Findlume.Cli -c Release --no-build -- search "QZ-104" --mode keyword --collection demo --extension .pdf
dotnet run --project src/Findlume.Cli -c Release --no-build -- search "Invoice" --mode filename --collection demo
```

For local embeddings, stop the host and run **one** of these from the root, then restart it.

```powershell
./scripts/models.ps1
```

```bash
bash scripts/models.sh
```

This optional download fetches the pinned [multilingual E5-small model](https://huggingface.co/intfloat/multilingual-e5-small/tree/614241f622f53c4eeff9890bdc4f31cfecc418b3/onnx) and tokenizer (~487 MB combined). SHA-256 checks run on download and at startup. See the upstream model card for license and usage conditions. Bash requires curl and sha256sum. After setup inference runs on CPU. Try searching for `Arbeit von zu Hause`.

## Choose folders

Configure roots on the **host** before starting it. The first configured root replaces the demo. Use a separate data folder for separate profiles. Use trusted folders, never a whole drive.

```powershell
$env:Findlume__Roots__notes = 'C:\Users\Me\Notes'
$env:Findlume__Roots__work = 'C:\Users\Me\WorkDocs'
$env:Findlume__DataDirectory = 'C:\Users\Me\FindlumeData'
dotnet run --project src/Findlume.Web
```

On Linux set the same environment variables with `export`. Set `Findlume__ModelDirectory` for custom weights location. Relative settings are resolved against the host content root. Removing a collection in configuration causes the next startup to purge its index entries. Source files are never deleted. The host rescans on startup, after watched changes and every five minutes. Up to 16 MiB per file, 300 PDF pages and 2,000 sections. Supported text extraction: UTF text, Markdown, `.cs`, PDF text layers, DOCX, PPTX and XLSX. Scans without text need future OCR.

## CLI and tools

Run in a second terminal with the server running. All CLI search results are JSON.

```sh
dotnet run --project src/Findlume.Cli --no-build -- status
dotnet run --project src/Findlume.Cli --no-build -- collections
dotnet run --project src/Findlume.Cli --no-build -- index demo
dotnet run --project src/Findlume.Cli --no-build -- search "invoice" --mode keyword --top 3 --collection demo --extension .pdf
```

The HTTP API requires the header `X-Findlume: 1`. Its endpoints are relative to `http://127.0.0.1:5187/api/v1/`. The request contract is deliberately flat. Search modes are keyword, semantic, hybrid, filename. One extension and collection per request.

```bash
curl -H 'X-Findlume: 1' -H 'Content-Type: application/json' \
  -d '{"query":"remote work","mode":"hybrid","topK":5,"collection":"demo","extension":".md"}' \
  http://127.0.0.1:5187/api/v1/search
```

GET collections, status, jobs/{id} (latest job per collection only), documents/{id}/passages?offset=0 (ten sections). POST collections/{id}/index schedules a scan. GET /health/live and /health/ready are outside the API prefix.

To grant an MCP client read access to a single collection, configure the local stdio process with the absolute path to the built CLI DLL. Keep the web host running. Example:

```json
{
  "mcpServers": {
    "findlume": {
      "command": "dotnet",
      "args": ["/absolute/path/src/Findlume.Cli/bin/Debug/net10.0/Findlume.Cli.dll", "mcp", "demo"]
    }
  }
}
```

The bridge exposes search_documents, list_collections, get_document_passages and get_index_status. An external AI client may forward excerpts to its provider. Never grant access to data you cannot share with that client.

## Container and operations

```sh
docker compose -f deploy/compose.yaml up --build
```

Stop the native host first. Host port 5187 binds only to loopback. Keep the container network private. The container listens on port 8080 and mounts read-only sources. The named data volume holds private text. Keep the SQLite index on local storage.

For a consistent **backup or reset**, stop the host and move the whole data directory (including WAL files) to a protected backup location. Start with a new empty directory to rebuild. To restore, stop again and restore the complete original directory with the matching configuration. Never move or remove source documents for this operation. The default development data directory is `src/Findlume.Web/data`.

## Tests and limitations

Run `python3 scripts/smoke.py` from the root after building and starting the demo. It needs Python 3 for verification only. It tests HTTP boundaries, PDF locators, retrieval, CLI validation, and all four MCP tools. Set `FINDLUME_TEST_MODEL` to an absolute model folder for real inference in xUnit. The Release build, publish output, and demo browser flows were checked on Windows. Linux CI, Docker, large datasets, and hostile documents still require validation. See [engineering notes](docs/STATUS.md) and [security](SECURITY.md) before use. Contributions should include a regression test with synthetic data.

Run the labelled evaluation separately with the Release build available and port 5187 free:

```powershell
python scripts/evaluate.py --output benchmarks/latest-results.json --csv benchmarks/latest-results.csv
```

The runner starts an isolated temporary host and creates 101 synthetic documents for 50 labelled queries. It records keyword, hybrid, and semantic metrics when the pinned E5 model is available. See [the evaluation notes](benchmarks/README.md) for what the baseline does and does not establish. Peak process memory is not measured by the standard-library-only runner.

[Apache License 2.0](LICENSE)
