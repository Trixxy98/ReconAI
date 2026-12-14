# Search API (FR08: retrieve supporting documents with citations)

`POST /api/v1/search` (policy ReadRecords: every role)

```json
{"query": "Who approves an adjustment above RM5,000?", "documentTypes": ["Policy"], "topK": 10}
```

| Field | Rule |
|---|---|
| `query` | 2–500 characters, in English or Malay, or an identifier such as `INV-2026-12522` |
| `documentTypes` | optional filter: `Policy`, `Receipt`, `RemittanceAdvice`, `Invoice`, `BankStatement`, `HistoricalCase`, `Other` |
| `topK` | 1–20 (default 8) |

Each result contains:
- `citation`, e.g. `POL-03-reconciliation-review-and-approval.md, section "3. Approval limits for adjustments"`;
- the passage text;
- `relevance`, the reranker score in [0, 1]. It measures how well the passage matches the question, **not**
  a confidence in any conclusion;
- `matchedTerms`, and `foundByMeaning` / `foundByKeyword`, which explain why the passage was found.

## Flow and safeguards

1. The backend takes the organisation from the JWT and calls the AI service's hybrid search with reranking
   (`docs/retrieval.md`). The AI service filters by that organisation in SQL, before ranking.
2. **Defence in depth.** The backend checks every returned document id again, through its own tenant
   filter, and drops anything that is not a Ready document of the caller's organisation. Drops are
   logged and counted in the audit entry; they should always be 0.
3. Audit action `DocumentSearch` records the query, the filters, the result count, the document ids and
   the number dropped.
4. Errors: a query that is too short or too long returns 400. While the AI service or its models are
   starting, the API returns 503. The backend waits at most 30 s.

The **Search** page in the frontend calls this endpoint. Query and type filter live in the URL, so a
search can be shared. Keyword matches are highlighted, and each result links to the document's passages.

## Evidence context for the LLM (AI service, internal)

`POST /ai/v1/retrieval/context` runs the same search, then assembles the evidence an LLM receives
(`app/retrieval/context.py`):

- Passages become sources `S1`, `S2`, …, in relevance order. An answer may cite only these ids, and
  week 5 day 4 checks the citations against them.
- The budget is 12,000 characters by default (about 3,000 tokens). A passage that does not fit is cut at a
  sentence end and marked `[...]`, or left out if less than 200 characters would remain; `omitted` counts
  those left out.
- Document text is **untrusted data**. It is wrapped in `<source id="S1" document="…" …>` blocks;
  attribute values are escaped, and control characters are removed. Anything in the text that looks like
  one of the delimiters (`<source`, `</source`, `<system`, `<instructions`) is defused, so a document
  cannot close its block or pretend to be an instruction. The text itself is kept, not silently deleted.
