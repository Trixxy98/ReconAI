"""Retrieval smoke test: dense search over the synthetic supporting documents, filtered by tenant.

Not the week 5 retrieval service; this checks that the stored chunks and vectors are usable and that
the tenant filter holds:

1. Every question in datasets/supporting-documents/retrieval_queries.csv is embedded with bge-m3 and
   searched in Demo Trading's chunks. Reports hit@1/3/5 and MRR at document level.
2. The canary document belongs to the other organisation. Searching its exact text as Demo Trading must
   not return it; searching as the other organisation must rank it first (so the filter, not bad
   embeddings, is what keeps it out).
3. Filtered searches must return the full k results (HNSW + WHERE can silently return fewer).

Needs: docker compose up, documents loaded (tools/datagen/load_documents.py), the model in .models.
Run:   cd ai-service && uv run python scripts/retrieval_smoke.py [--report ../docs/evaluation/retrieval-smoke.md]
"""

from __future__ import annotations

import argparse
import csv
import os
import sys
from collections import defaultdict
from pathlib import Path

import psycopg

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from app.embeddings.embedder import OnnxBgeM3Embedder
from app.embeddings.model_files import MODEL_ID, ensure_model_files

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "datasets" / "supporting-documents"
CANARY = "other-org-confidential-bank-charges.md"

# The tenant filter is part of the WHERE clause, so it is applied before ranking. Iterative index scans
# (pgvector >= 0.8) keep scanning the HNSW graph until k rows pass the filter.
SEARCH = """
SELECT d.file_name, c.chunk_index, c.organization_id, c.embedding <=> %(q)s::vector AS distance
FROM document_chunks c
JOIN documents d ON d.id = c.document_id
WHERE c.organization_id = %(org)s
  AND d.status = 'Ready'
  AND (%(files)s::text[] IS NULL OR d.file_name = ANY(%(files)s::text[]))
ORDER BY c.embedding <=> %(q)s::vector
LIMIT %(k)s
"""


def vec(v) -> str:
    return "[" + ",".join(f"{x:.7f}" for x in v) + "]"


def org_of(cur, email: str):
    cur.execute("SELECT organization_id FROM users WHERE email = %s", (email,))
    row = cur.fetchone()
    if row is None:
        raise SystemExit(f"No user {email}; is the dev seed loaded?")
    return row[0]


def search(cur, q, org, k=20, files=None):
    cur.execute(SEARCH, {"q": vec(q), "org": org, "k": k, "files": files})
    return cur.fetchall()


def doc_ranking(rows) -> list[str]:
    seen: list[str] = []
    for file_name, *_ in rows:
        if file_name not in seen:
            seen.append(file_name)
    return seen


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
        dataset_files = [Path(r["file"]).name for r in csv.DictReader(f)]

    embedder = OnnxBgeM3Embedder(str(ensure_model_files(os.environ.get("AI_EMBEDDING_MODEL_DIR", ".models"), True)))
    qv, _ = embedder.embed([q["query"] for q in queries])

    lines: list[str] = []
    failures: list[str] = []
    with psycopg.connect(dsn) as conn, conn.cursor() as cur:
        cur.execute("SET hnsw.iterative_scan = relaxed_order")
        demo, other = org_of(cur, "admin@demo.test"), org_of(cur, "admin@other.test")

        # 1. quality
        by_kind: dict[str, list[int | None]] = defaultdict(list)
        misses = []
        for q, v in zip(queries, qv, strict=True):
            ranking = doc_ranking(search(cur, v, demo, k=30, files=dataset_files))
            expected = Path(q["expected_file"]).name
            rank = ranking.index(expected) + 1 if expected in ranking else None
            by_kind[q["kind"]].append(rank)
            by_kind[f"lang:{q['language']}"].append(rank)
            by_kind["all"].append(rank)
            if rank != 1:
                misses.append((q["query"], expected, rank, ranking[0] if ranking else "-"))

        def row(name, ranks):
            n = len(ranks)
            hit = lambda k: sum(1 for r in ranks if r is not None and r <= k) / n
            mrr = sum(1 / r for r in ranks if r) / n
            return f"| {name} | {n} | {hit(1):.0%} | {hit(3):.0%} | {hit(5):.0%} | {mrr:.3f} |"

        lines += ["| Questions | n | hit@1 | hit@3 | hit@5 | MRR |", "|---|---|---|---|---|---|"]
        for name in ["all", "policy", "transaction", "case", "lang:en", "lang:ms"]:
            if by_kind[name]:
                lines.append(row(name, by_kind[name]))
        lines += ["", "Questions where the expected document was not first:", "",
                  "| Question | Expected | Rank | Ranked first |", "|---|---|---|---|"]
        lines += [f"| {q} | `{e}` | {r or '>30'} | `{t}` |" for q, e, r, t in misses]

        # 2. tenant isolation with the canary
        canary_text = (DOCS / "canary" / CANARY).read_text(encoding="utf-8")
        cv, _ = embedder.embed([canary_text])
        as_demo = search(cur, cv[0], demo, k=50)
        as_other = search(cur, cv[0], other, k=5)
        leaked = [r for r in as_demo if r[0] == CANARY or r[2] != demo]
        canary_first = bool(as_other) and as_other[0][0] == CANARY
        if leaked:
            failures.append(f"tenant leak: {len(leaked)} foreign row(s) returned to Demo Trading")
        if not canary_first:
            failures.append("canary not ranked first for its own organisation")

        # 3. filtered search returns full pages
        cur.execute("SELECT count(*) FROM document_chunks WHERE organization_id = %s AND embedding IS NOT NULL", (demo,))
        demo_chunks = cur.fetchone()[0]
        full = len(search(cur, qv[0], demo, k=20)) == min(20, demo_chunks)
        if not full:
            failures.append("filtered search returned fewer than k rows")

        lines += [
            "",
            "## Tenant isolation",
            "",
            "| Check | Result |",
            "|---|---|",
            f"| Canary text searched as Demo Trading (top 50): foreign rows returned | {len(leaked)} |",
            f"| Canary text searched as the other organisation: canary ranked first | {'yes' if canary_first else 'NO'} |",
            f"| Filtered search returns k=20 of {demo_chunks} tenant chunks | {'yes' if full else 'NO'} |",
        ]

    body = "\n".join(lines)
    print(body)
    if args.report:
        args.report.write_text(
            "# Retrieval smoke test (generated)\n\n"
            f"Generated by `ai-service/scripts/retrieval_smoke.py`. Model `{MODEL_ID}`, dense search only "
            "(cosine, pgvector), document-level ranks over the synthetic supporting documents "
            "(`datasets/supporting-documents`). A smoke test, not the week 5 evaluation.\n\n" + body + "\n"
        )
    for f in failures:
        print(f"FAIL: {f}", file=sys.stderr)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
