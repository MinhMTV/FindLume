# Retrieval evaluation

Run from the repository root after a Release build. Stop any existing Findlume host first; the runner uses port 5187.

```powershell
dotnet build -c Release
python scripts/evaluate.py --output benchmarks/latest-results.json --csv benchmarks/latest-results.csv
```

The runner creates a temporary collection containing 20 topic documents, the synthetic PDF invoice, and 80 distractor documents. It uses the 50 fixed labels in `queries.json`, with 40 positive questions and 10 intentionally unrelated no-hit questions. It starts the built Web executable directly and removes the temporary collection after the host stops.

Keyword, hybrid, and semantic queries use the same index and top-10 limit. Semantic is omitted when the pinned local E5 model is unavailable. Latency includes a warm-up query per mode. The reported indexing interval includes host startup. No relevance threshold is applied to semantic scores, so its no-hit accuracy can be zero while Recall@10 is high. Scores are ranks, not probabilities.

`latest-results.json` and `latest-results.csv` are one measured Windows run, not a performance promise. The standard-library-only runner does not measure process RSS. For a publication-quality comparison, review labels independently, run multiple repetitions, add Linux measurements, and report hardware and resource use.

## Resource profile

`Findlume.ResourceProfile` creates 250 synthetic Markdown files in an isolated temporary folder, indexes them with the pinned local E5-small model, runs a hybrid query repeatedly, and records indexing wall/CPU time, query p50/p95, peak working set and SQLite size. Run it on Windows with the local E5 model configured through `FINDLUME_TEST_MODEL`:

```powershell
$env:FINDLUME_TEST_MODEL = 'C:\path\to\models'
dotnet run --project benchmarks/Findlume.ResourceProfile -c Release
```

The recorded [resource profile](resource-profile.json) is a single small synthetic workload on Windows 11 / .NET 10. It measured 250 files, 24.59 seconds indexing wall time, 48 seconds process CPU time, 22.68/77.53 ms hybrid-query p50/p95, 880.3 MiB peak process working set and a 3.38 MiB database. The reported process memory includes startup and E5 model loading. It is an observation, not a hard ceiling, and should not be extrapolated to a whole drive or to local answer generation. Repeat on the target machine and corpus size before changing broad-scan defaults.

For a CPU-only GGUF inference smoke test using only one synthetic fact:

```powershell
dotnet run --project benchmarks/Findlume.RagProfile -c Release -- C:\path\to\model.gguf
```

This verifies model loading, local inference and citation validation. A failed answer/citation check is meaningful evidence that the chosen model did not pass; it should not be treated as an application crash or hidden as a successful quality result.
