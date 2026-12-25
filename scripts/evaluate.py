"""Run the labelled synthetic retrieval evaluation against a temporary local host."""
import argparse
import csv
import json
import math
import os
import platform
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.request
from pathlib import Path
from statistics import median

ROOT = Path(__file__).resolve().parents[1]
API = "http://127.0.0.1:5187/api/v1/"
TOPICS = [
    ("topic-01.md", "Employees may work from a home office on Fridays when a manager approves the remote work policy."),
    ("topic-02.md", "Purchase records should include a supplier, amount, invoice date, and an identifier for later review."),
    ("topic-03.cs", "namespace Bench; public sealed class ConnectionOptions { public int ConnectionTimeoutSeconds { get; init; } = 30; }"),
    ("topic-04.md", "The summer garden grows tomatoes, basil, and sweet peppers in raised beds."),
    ("topic-05.md", "SQLite keeps recent index writes in the write ahead log. A checkpoint later merges WAL pages into the database."),
    ("topic-06.md", "The read only MCP bridge exposes search_documents, get_document_passages, list_collections, and get_index_status."),
    ("topic-07.md", "A PDF text result stores a one based page locator so a user can return to the original page."),
    ("topic-08.md", "Findlume uses the current operating system account and has no built in sign in or password screen."),
    ("topic-09.md", "Collection paths are resolved below an explicitly allowed root. Traversal and reparse points are rejected."),
    ("topic-10.md", "The multilingual E5 small embedding model runs locally with the query prefix and passage prefix."),
    ("topic-11.md", "Search filters restrict candidates to the selected collection and normalized file extension before ranking."),
    ("topic-12.md", "Reciprocal Rank Fusion combines one based keyword and semantic ranks with the initial constant k equal to 60."),
    ("topic-13.md", "A renamed source file is detected by reconciliation. The old path is removed and the new revision is indexed."),
    ("topic-14.md", "Index jobs persist their queued, running, partial, ready, failed, and cancelled states and can resume after restart."),
    ("topic-15.md", "SQLite FTS5 uses BM25 to order lexical matches. Lower BM25 values are ranked before higher values."),
    ("topic-16.md", "The model setup verifies each downloaded model and tokenizer file using a pinned SHA-256 checksum."),
    ("topic-17.md", "Docker mounts original documents read only. The application writes its SQLite index to a separate data volume."),
    ("topic-18.cs", "namespace Findlume.Core; public record SearchRequest(string Query, int TopK);"),
    ("topic-19.md", "After filesystem watcher overflow, a full reconciliation scan detects changes that were missed by events."),
    ("topic-20.md", "Local indexing sends no telemetry and does not require a cloud account or an external model endpoint."),
]


def request(path, body=None):
    headers = {"X-Findlume": "1", "Content-Type": "application/json"}
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(API + path, data=data, headers=headers)
    with urllib.request.urlopen(req, timeout=120) as response:
        return json.load(response)


def percentile(values, fraction):
    ordered = sorted(values)
    return ordered[max(0, math.ceil(fraction * len(ordered)) - 1)] if ordered else None


def evaluate_mode(mode, queries):
    request("search", {"query": "warmup", "mode": mode, "collection": "evaluation", "topK": 10})
    latencies, reciprocal_ranks, recalls, ndcgs = [], [], [], []
    no_hit_count = no_hit_correct = 0
    for query in queries:
        started = time.perf_counter()
        result = request("search", {"query": query["query"], "mode": mode,
                                     "collection": "evaluation", "topK": 10})
        latencies.append((time.perf_counter() - started) * 1000)
        paths = [item["path"] for item in result["results"]]
        relevant = query["relevant"]
        if not relevant:
            no_hit_count += 1
            no_hit_correct += not paths
            continue
        ranks = [paths.index(path) + 1 for path in relevant if path in paths]
        reciprocal_ranks.append(1 / min(ranks) if ranks else 0)
        recalls.append(len(ranks) / len(relevant))
        dcg = sum(1 / math.log2(rank + 1) for rank in ranks)
        ideal = sum(1 / math.log2(rank + 1) for rank in range(1, min(len(relevant), 10) + 1))
        ndcgs.append(dcg / ideal if ideal else 0)
    return {
        "mode": mode,
        "modeUsed": result.get("modeUsed"),
        "positiveQueryCount": len(reciprocal_ranks),
        "noHitQueryCount": no_hit_count,
        "recallAt10": sum(recalls) / len(recalls) if recalls else None,
        "mrrAt10": sum(reciprocal_ranks) / len(reciprocal_ranks) if reciprocal_ranks else None,
        "ndcgAt10": sum(ndcgs) / len(ndcgs) if ndcgs else None,
        "noHitAccuracy": no_hit_correct / no_hit_count if no_hit_count else None,
        "p50LatencyMs": median(latencies) if latencies else None,
        "p95LatencyMs": percentile(latencies, .95),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "benchmarks" / "latest-results.json")
    parser.add_argument("--csv", type=Path, help="Also write one summary row per search mode.")
    args = parser.parse_args()
    queries = json.loads((ROOT / "benchmarks" / "queries.json").read_text(encoding="utf-8"))

    with tempfile.TemporaryDirectory(prefix="findlume-eval-") as temporary:
        temporary = Path(temporary)
        corpus, data = temporary / "documents", temporary / "data"
        corpus.mkdir()
        for name, body in TOPICS:
            (corpus / name).write_text(body, encoding="utf-8")
        shutil.copyfile(ROOT / "samples" / "demo" / "Invoice.pdf", corpus / "evaluation-invoice.pdf")
        for number in range(80):
            (corpus / f"decoy-{number:03}.md").write_text(
                f"Synthetic unrelated archive item {number:03}. "
                f"This record describes a fictional museum catalog and its inventory note.\n", encoding="utf-8")

        environment = os.environ.copy()
        for key in list(environment):
            if key.startswith("Findlume__Roots__"):
                del environment[key]
        environment["Findlume__Roots__evaluation"] = str(corpus)
        environment["Findlume__DataDirectory"] = str(data)
        web = ROOT / "src" / "Findlume.Web"
        executable = web / "bin" / "Release" / "net10.0" / "Findlume.Web.exe"
        command = [str(executable)] if os.name == "nt" else ["dotnet", str(executable.with_suffix(".dll"))]
        host = subprocess.Popen(command, cwd=web, env=environment, stdout=subprocess.DEVNULL,
                                stderr=subprocess.PIPE, text=True)
        started = time.perf_counter()
        try:
            deadline = time.monotonic() + 180
            status = None
            while time.monotonic() < deadline:
                if host.poll() is not None:
                    raise RuntimeError(f"Evaluation host exited with {host.returncode}: {host.stderr.read()}")
                try:
                    status = request("status")
                    jobs = [job for job in status["jobs"] if job["collection"] == "evaluation"]
                    if jobs and jobs[0]["state"] in ("ready", "partial", "failed"):
                        break
                except Exception:
                    pass
                time.sleep(.5)
            else:
                raise TimeoutError("The temporary evaluation collection did not finish indexing.")

            job = jobs[0]
            if job["state"] != "ready":
                raise RuntimeError(f"Evaluation indexing ended in {job['state']}: {job.get('errorCode')}")
            model = status["index"].get("model")
            modes = ["keyword", "hybrid"] + (["semantic"] if model else [])
            results = [evaluate_mode(mode, queries) for mode in modes]
            report = {
                "generatedUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
                "platform": platform.platform(),
                "cpuCount": os.cpu_count(),
                "modelRevision": model,
                "documentCount": job["Result"]["checked"] if "Result" in job else job["result"]["checked"],
                "passageCount": next(item["passages"] for item in status["index"]["counts"]
                                      if item["collection"] == "evaluation"),
                "startupAndIndexSeconds": round(time.perf_counter() - started, 3),
                "queryCount": len(queries),
                "labelledNoHitCount": sum(not item["relevant"] for item in queries),
                "peakHostRssBytes": None,
                "peakHostRssNote": "Not measured; the runner uses Python standard library only.",
                "results": results,
            }
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
            if args.csv:
                args.csv.parent.mkdir(parents=True, exist_ok=True)
                with args.csv.open("w", newline="", encoding="utf-8") as stream:
                    writer = csv.DictWriter(stream, fieldnames=list(results[0]))
                    writer.writeheader()
                    writer.writerows(results)
            print(json.dumps(report, indent=2))
        finally:
            host.terminate()
            try:
                host.wait(timeout=10)
            except subprocess.TimeoutExpired:
                host.kill()
                host.wait(timeout=5)


if __name__ == "__main__":
    main()
