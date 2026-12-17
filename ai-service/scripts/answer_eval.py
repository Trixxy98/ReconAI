"""Evaluate grounded policy answers on datasets/supporting-documents/answer_questions.csv.

Runs the production path for each question: hybrid search with reranking, context assembly, the LLM and the
claim checks (app/generation/answer.py). Two kinds of provider:

  --provider configured   the LLM from the environment (AI_LLM_PROVIDER / AI_LLM_MODEL), e.g. Ollama qwen3:4b
  --provider fake         an adversarial fake that mixes one faithful claim with an invented number, an
                          invented citation and an uncited claim; it measures whether the checks catch them

Scoring is deterministic and deliberately simple:
- answerable questions: answered, the expected fact appears in the kept claims (any listed alternative),
  the expected document is cited, and the answer is in the question's language;
- unanswerable questions: the model does not claim an answer.
The fact check cannot tell a correct sentence from a wrong one that happens to contain the right words, so
every answer is also printed in the report for a person to read.

Run inside the AI service container, so the deployed models are measured (see retrieval_smoke.py):
  set -a; . ./.env; set +a; docker compose stop ai-service
  docker compose run --rm --no-deps -v "$PWD/datasets:/datasets:ro" -v "$PWD/ai-service/scripts:/app/scripts:ro" \\
    -v "$PWD/docs/evaluation:/out" -e SMOKE_DATABASE_URL="postgresql://reconai:$POSTGRES_PASSWORD@postgres:5432/reconai" \\
    ai-service /app/.venv/bin/python scripts/answer_eval.py --provider configured --report /out/answer-eval-ollama.md
  docker compose start ai-service
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import re
import statistics
import sys
from dataclasses import dataclass
from pathlib import Path

import psycopg

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from app.config import get_settings
from app.embeddings.embedder import OnnxBgeM3Embedder
from app.embeddings.model_files import RERANKER_INT8, ensure_model_files
from app.generation.answer import PROMPT_VERSION, Answer, answer
from app.generation.providers import LlmResult, create_provider
from app.reranking.reranker import OnnxReranker
from app.retrieval import search as retrieval
from app.retrieval.context import EvidenceContext, assemble

DATASET = Path(os.environ.get("DATASET_DIR", "/datasets/supporting-documents"))
if not DATASET.exists():
    DATASET = Path(__file__).resolve().parents[2] / "datasets" / "supporting-documents"

MALAY = {"yang", "dan", "dalam", "ialah", "adalah", "akan", "oleh", "untuk", "tidak", "bank", "dengan", "kepada",
         "selepas", "sebelum", "perlu", "mesti", "hari", "bulan", "tempoh", "pelarasan", "kewangan", "diluluskan"}
ENGLISH = {"the", "and", "is", "are", "of", "to", "be", "by", "with", "must", "within", "after", "before", "which",
           "approved", "recorded", "an", "a", "on", "that"}


class AdversarialFake:
    """Per question: one faithful claim, one invented figure, one invented source id, one uncited claim."""

    name = "fake"
    model = "adversarial-fake"
    _SOURCE = re.compile(r'<source id="(S\d+)"[^>]*>\n(.*?)\n</source>', re.DOTALL)

    def generate(self, system, user, schema, max_tokens=4000) -> LlmResult:
        sources = self._SOURCE.findall(user)
        sid, text = sources[0]
        first = re.split(r"(?<=[.!?])\s", text.strip(), maxsplit=1)[0]
        claims = [
            {"statement": first, "source_ids": [sid]},
            {"statement": "The approval limit is RM987,654.", "source_ids": [sid]},
            {"statement": first, "source_ids": ["S99"]},
            {"statement": "This is always allowed.", "source_ids": []},
        ]
        out = {"status": "answered", "claims": claims, "missing": ""}
        return LlmResult(json.dumps(out), self.model, False, 0, 0, 0)


@dataclass
class Row:
    q: dict
    result: Answer
    context: EvidenceContext

    def text(self) -> str:
        return " ".join(c.statement for c in self.result.claims).lower()

    def cited_files(self) -> set[str]:
        by_id = {s.id: s.file_name for s in self.context.sources}
        return {by_id[i] for c in self.result.claims for i in c.source_ids if i in by_id}

    @property
    def answerable(self) -> bool:
        return self.q["kind"] == "answerable"

    @property
    def answered(self) -> bool:
        return self.result.status == "answered" and bool(self.result.claims)

    def fact(self) -> bool:
        return any(alt.strip().lower() in self.text() for alt in self.q["must_include"].split("|"))

    def cites_expected(self) -> bool:
        return self.q["expected_file"] in self.cited_files()

    def language(self) -> str | None:
        words = re.findall(r"[a-z]+", self.text())
        if not words:
            return None
        ms, en = sum(w in MALAY for w in words), sum(w in ENGLISH for w in words)
        return "ms" if ms > en else "en"


def pct(values: list[bool]) -> str:
    return f"{sum(values)}/{len(values)} ({sum(values) / len(values):.0%})" if values else "-"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--provider", choices=["configured", "fake"], default="configured")
    ap.add_argument("--report", type=Path)
    ap.add_argument("--only", help="comma-separated question ids")
    args = ap.parse_args()

    settings = get_settings()
    provider = AdversarialFake() if args.provider == "fake" else create_provider(settings)
    if provider is None:
        print("AI_LLM_PROVIDER=disabled; nothing to evaluate.")
        return 1
    with open(DATASET / "answer_questions.csv", encoding="utf-8") as f:
        questions = list(csv.DictReader(f))
    if args.only:
        wanted = set(args.only.split(","))
        questions = [q for q in questions if q["id"] in wanted]

    root = settings.embedding_model_dir
    embedder = OnnxBgeM3Embedder(str(ensure_model_files(root, True)))
    reranker = OnnxReranker(str(ensure_model_files(root, True, RERANKER_INT8)), "model_int8.onnx", "int8")
    dsn = os.environ.get("SMOKE_DATABASE_URL") or settings.database_url

    rows: list[Row] = []
    with psycopg.connect(dsn) as conn:
        demo = conn.execute("SELECT organization_id FROM users WHERE email = 'admin@demo.test'").fetchone()[0]
        for q in questions:
            vector = embedder.embed([q["question"]])[0][0].tolist()
            types = q["document_types"].split("|") if q["document_types"] else None
            hits = retrieval.search(conn, demo, q["question"], vector, "hybrid", 8, types, reranker=reranker.score)
            ctx = assemble(hits)
            result = answer(q["question"], ctx, provider)
            rows.append(Row(q, result, ctx))
            print(f"{q['id']}: {result.status}, {len(result.claims)} kept, {len(result.rejected)} removed, "
                  f"{result.latency_ms} ms", flush=True)

    lines = report(rows, provider, args.provider)
    text = "\n".join(lines) + "\n"
    if args.report:  # written before printing, so a closed stdout pipe cannot lose it
        args.report.write_text(text, encoding="utf-8")
    print(text)
    return 0


def report(rows: list[Row], provider, kind: str) -> list[str]:
    ans = [r for r in rows if r.answerable]
    una = [r for r in rows if not r.answerable]
    ms = [r for r in ans if r.q["language"] == "ms"]
    lat = [r.result.latency_ms for r in rows if r.result.latency_ms is not None]
    removed = sum(len(r.result.rejected) for r in rows)
    kept = sum(len(r.result.claims) for r in rows)
    lines = [
        f"# Answer evaluation: {provider.name} / {provider.model}",
        "",
        (f"Generated by `ai-service/scripts/answer_eval.py --provider {kind}`. Prompt `{PROMPT_VERSION}`. "
         f"{len(rows)} questions from `datasets/supporting-documents/answer_questions.csv`; retrieval is hybrid "
         "search with reranking, 8 passages, policies only."),
        "",
        "| Measure | Result |",
        "|---|---|",
    ]
    if kind == "fake":
        reasons: dict[str, int] = {}
        for r in rows:
            for c in r.result.rejected:
                key = c.reason.split(":")[0].split(" S")[0]
                reasons[key] = reasons.get(key, 0) + 1
        lines += [
            f"| Faithful claims kept | {kept}/{len(rows)} |",
            f"| Planted bad claims removed | {removed}/{3 * len(rows)} |",
        ] + [f"| Removed because: {k} | {v} |" for k, v in sorted(reasons.items())]
        return lines

    lines += [
        f"| Answerable: answered | {pct([r.answered for r in ans])} |",
        f"| Answerable: expected fact in the answer | {pct([r.fact() for r in ans])} |",
        f"| Answerable: expected policy cited | {pct([r.cites_expected() for r in ans])} |",
        f"| Malay questions answered in Malay | {pct([r.language() == 'ms' for r in ms])} |",
        f"| Unanswerable: correctly declined | {pct([not r.answered for r in una])} |",
        f"| Claims kept / removed by the checks | {kept} / {removed} |",
        f"| Unusable output (schema) or refusal | {sum(r.result.status in ('invalid_output', 'refused') for r in rows)} |",
        f"| Latency median / max | {statistics.median(lat) / 1000:.1f} s / {max(lat) / 1000:.1f} s |" if lat else "",
        "",
        "## Per question",
        "",
        "| Id | Status | Fact | Cites expected | Language | Kept | Removed | Time |",
        "|---|---|---|---|---|---|---|---|",
    ]
    for r in rows:
        yes = lambda b: "yes" if b else "**no**"
        fact = yes(r.fact()) if r.answerable else "-"
        cited = yes(r.cites_expected()) if r.answerable else "-"
        lang = r.language() or "-"
        if r.q["language"] == "ms" and lang == "en":
            lang = "**en**"
        lines.append(f"| {r.q['id']} | {r.result.status} | {fact} | {cited} | {lang} | {len(r.result.claims)} | "
                     f"{len(r.result.rejected)} | {(r.result.latency_ms or 0) / 1000:.1f} s |")
    lines += ["", "## Answers (for a person to read)", ""]
    for r in rows:
        lines.append(f"**{r.q['id']}. {r.q['question']}** ({r.result.status})")
        lines.append("")
        by_id = {s.id: s.file_name for s in r.context.sources}
        for c in r.result.claims:
            cites = ", ".join(f"{i} {by_id.get(i, '?')}" for i in c.source_ids)
            lines.append(f"- {c.statement} [{cites}]")
        for c in r.result.rejected:
            lines.append(f"- ~~{c.statement}~~ removed: {c.reason}")
        if r.result.missing:
            lines.append(f"- Missing: {r.result.missing}")
        lines.append("")
    return lines


if __name__ == "__main__":
    raise SystemExit(main())
