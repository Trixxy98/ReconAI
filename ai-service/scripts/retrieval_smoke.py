"""Retrieval check over the synthetic supporting documents: quality per search mode, and tenant isolation.

1. Every question in datasets/supporting-documents/retrieval_queries.csv is searched as Demo Trading with
   the production search code (app.retrieval.search) in dense, keyword and hybrid mode. Reports hit@1/3/5
   and MRR at document level. Documents outside the dataset (ad-hoc uploads) are ignored when ranking.
2. The canary document belongs to the other organisation. Searching its exact text as Demo Trading must
   not return it; searching as the other organisation must rank it first (so the filter, not bad
   embeddings, is what keeps it out).
3. Filtered dense searches must return the full k results (HNSW + WHERE can silently return fewer).

Run it **inside the AI service container**, so it measures the deployed runtime: int8 kernels differ between
macOS and Linux, and reranker scores moved by ~0.02 between the two, enough to flip close rankings.
Needs the documents loaded (tools/datagen/load_documents.py). From the repository root:

  set -a; . ./.env; set +a; docker compose stop ai-service
  docker compose run --rm --no-deps -v "$PWD/datasets:/datasets:ro" -v "$PWD/ai-service/scripts:/app/scripts:ro" \
    -v "$PWD/docs/evaluation:/out" -e POSTGRES_PASSWORD \
    -e SMOKE_DATABASE_URL="postgresql://reconai:$POSTGRES_PASSWORD@postgres:5432/reconai" \
    ai-service /app/.venv/bin/python scripts/retrieval_smoke.py --report /out/retrieval-smoke.md
  docker compose start ai-service
"""

from __future__ import annotations

import argparse
import csv
import os
import sys
import time
from collections import defaultdict
from pathlib import Path

import psycopg

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from app.embeddings.embedder import OnnxBgeM3Embedder
from app.embeddings.model_files import MODEL_ID, RERANKER_FP32, RERANKER_INT8, ensure_model_files
from app.reranking.reranker import OnnxReranker
from app.retrieval import search as retrieval

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "datasets" / "supporting-documents"
CANARY = "other-org-confidential-bank-charges.md"
MODES = ("dense", "keyword", "hybrid")
CONFIGS = ("dense", "keyword", "hybrid", "hybrid+rerank int8", "hybrid+rerank fp32")
GROUPS = ["all", "policy", "transaction", "case", "lang:en", "lang:ms"]


def org_of(conn, email: str):
    row = conn.execute("SELECT organization_id FROM users WHERE email = %s", (email,)).fetchone()
    if row is None:
        raise SystemExit(f"No user {email}; is the dev seed loaded?")
    return row[0]


def doc_ranking(hits, allowed: set[str]) -> list[str]:
    seen: list[str] = []
    for h in hits:
        if h.file_name in allowed and h.file_name not in seen:
            seen.append(h.file_name)
    return seen


def metrics(ranks: list[int | None]) -> tuple[float, float, float, float]:
    n = len(ranks)

    def hit(k: int) -> float:
        return sum(1 for r in ranks if r is not None and r <= k) / n

    return hit(1), hit(3), hit(5), sum(1 / r for r in ranks if r) / n


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--report", type=Path)
    args = ap.parse_args()

    password = os.environ.get("POSTGRES_PASSWORD")
    if not password:
        print("Set POSTGRES_PASSWORD (e.g. `set -a; . ../.env; set +a`).", file=sys.stderr)
        return 2
    dsn = os.environ.get("SMOKE_DATABASE_URL", f"postgresql://reconai:{password}@localhost:5432/reconai")

    with open(DOCS / "retrieval_queries.csv", newline="") as f:
        queries = list(csv.DictReader(f))
    with open(DOCS / "manifest.csv", newline="") as f:
        dataset_files = {Path(r["file"]).name for r in csv.DictReader(f)}

    embedder = OnnxBgeM3Embedder(str(ensure_model_files(os.environ.get("AI_EMBEDDING_MODEL_DIR", ".models"), True)))
    qv, _ = embedder.embed([q["query"] for q in queries])
    root = os.environ.get("AI_EMBEDDING_MODEL_DIR", ".models")
    rerankers = {
        "hybrid+rerank int8": OnnxReranker(str(ensure_model_files(root, True, RERANKER_INT8)), "model_int8.onnx", "int8"),
        "hybrid+rerank fp32": OnnxReranker(str(ensure_model_files(root, True, RERANKER_FP32)), "model.onnx", "fp32"),
    }

    lines: list[str] = []
    failures: list[str] = []
    with psycopg.connect(dsn) as conn:
        demo, other = org_of(conn, "admin@demo.test"), org_of(conn, "admin@other.test")

        # 1. quality per mode
        ranks: dict[str, dict[str, list[int | None]]] = {c: defaultdict(list) for c in CONFIGS}
        seconds: dict[str, float] = defaultdict(float)
        misses: list[tuple[str, str, int | None, str]] = []
        best = CONFIGS[3]
        for q, v in zip(queries, qv, strict=True):
            expected = Path(q["expected_file"]).name
            for config in CONFIGS:
                mode = config.split("+")[0]
                scorer = rerankers[config].score if config in rerankers else None
                started = time.perf_counter()
                hits = retrieval.search(conn, demo, q["query"], v.tolist(), mode, top_k=20, reranker=scorer)
                seconds[config] += time.perf_counter() - started
                ranking = doc_ranking(hits, dataset_files)
                rank = ranking.index(expected) + 1 if expected in ranking else None
                for group in ("all", q["kind"], f"lang:{q['language']}"):
                    ranks[config][group].append(rank)
                if config == best and rank != 1:
                    misses.append((q["query"], expected, rank, ranking[0] if ranking else "-"))

        lines += ["| Questions | n | Method | hit@1 | hit@3 | hit@5 | MRR |", "|---|---|---|---|---|---|---|"]
        for group in GROUPS:
            for config in CONFIGS:
                r = ranks[config][group]
                if r:
                    h1, h3, h5, mrr = metrics(r)
                    lines.append(f"| {group} | {len(r)} | {config} | {h1:.0%} | {h3:.0%} | {h5:.0%} | {mrr:.3f} |")
        lines += ["", "Search time per question where this ran (query embedding not included):", "",
                  "| Method | ms |", "|---|---|"]
        lines += [f"| {c} | {seconds[c] / len(queries) * 1000:.0f} |" for c in CONFIGS]
        lines += ["", f"{best}: questions where the expected document was not first:", "",
                  "| Question | Expected | Rank | Ranked first |", "|---|---|---|---|"]
        lines += [f"| {q} | `{e}` | {r or '>20'} | `{t}` |" for q, e, r, t in misses] or ["| (none) | | | |"]

        # 2. tenant isolation with the canary, in every mode
        canary_text = (DOCS / "canary" / CANARY).read_text(encoding="utf-8")
        cv = embedder.embed([canary_text])[0][0].tolist()
        lines += ["", "## Tenant isolation", "", "| Check | Result |", "|---|---|"]
        for mode in MODES:
            as_demo = retrieval.search(conn, demo, canary_text, cv, mode, top_k=20)
            as_other = retrieval.search(conn, other, canary_text, cv, mode, top_k=5)
            leaked = [h for h in as_demo if h.file_name == CANARY]
            first = bool(as_other) and as_other[0].file_name == CANARY
            if leaked:
                failures.append(f"{mode}: canary returned to Demo Trading")
            if not first:
                failures.append(f"{mode}: canary not ranked first for its own organisation")
            lines.append(f"| {mode}: canary returned to Demo Trading (top 20) | {'YES' if leaked else 'no'} |")
            lines.append(f"| {mode}: canary ranked first for the other organisation | {'yes' if first else 'NO'} |")

        # 3. filtered dense search returns full pages
        demo_chunks = conn.execute(
            "SELECT count(*) FROM document_chunks WHERE organization_id = %s AND embedding IS NOT NULL", (demo,)
        ).fetchone()[0]
        full = len(retrieval.search(conn, demo, queries[0]["query"], qv[0].tolist(), "dense", top_k=20)) == min(20, demo_chunks)
        if not full:
            failures.append("filtered dense search returned fewer than k rows")
        lines.append(f"| Filtered dense search returns k=20 of {demo_chunks} tenant chunks | {'yes' if full else 'NO'} |")

    body = "\n".join(lines)
    print(body)
    if args.report:
        args.report.write_text(
            "# Retrieval smoke test (generated)\n\n"
            f"Generated by `ai-service/scripts/retrieval_smoke.py` with the production search code. Model "
            f"`{MODEL_ID}`; keyword search is BM25 over PostgreSQL full-text; hybrid is reciprocal rank fusion; "
            "reranking is bge-reranker-v2-m3 over the top 20 fused candidates, followed by duplicate removal. "
            "Document-level ranks over the synthetic supporting documents (`datasets/supporting-documents`), "
            f"{len(queries)} questions. A smoke test on a small corpus, not a benchmark.\n\n" + body + "\n"
        )
    for f in failures:
        print(f"FAIL: {f}", file=sys.stderr)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
