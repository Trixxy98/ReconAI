# Retrieval

AI service, `app/retrieval/search.py`, endpoint `POST /ai/v1/retrieval/search`. Internal only: the
backend sends `X-Internal-Api-Key` and the organisation from the user's JWT as `X-Organization-Id`.

```json
{"query": "How much did Orkid Medical Supplies pay for INV-2026-12522?", "top_k": 8,
 "mode": "hybrid", "document_types": ["RemittanceAdvice", "Receipt"], "rerank": true}
```

`mode` is `hybrid` (default), `dense` or `keyword`. `top_k` ranges from 1 to 20. Each result carries the
chunk text, document, page, section, and the ranks and scores of each method, so a person can see why it
was found.

## Methods

| Method | How | Good at |
|---|---|---|
| Dense | bge-m3 cosine, pgvector HNSW | meaning, paraphrase, English and Malay |
| Keyword | PostgreSQL full-text (`simple` config, no stemming) scored with **BM25** | invoice numbers, voucher numbers, amounts, names |
| Hybrid | reciprocal rank fusion of the top 50 of each (k = 60) | both, without calibrating two score scales |

**Identifiers and amounts.** The default parser splits `INV-2026-12522` into `inv`, `-2026` and
`-12522`. The SQL function `reconai_search_text()` therefore also indexes `INV202612522`, and indexes
`1,734.85` as `1734.85`. It feeds the stored `document_chunks.search_vector` column (GIN index), and
queries are tokenised with the same function, so the index and the queries always agree.

**BM25.** PostgreSQL's `ts_rank` has no inverse document frequency, so words like "bank" would outweigh
an invoice number. Document frequencies come from the GIN index for the tenant's chunks. Term frequencies
come from the stored tsvector. Document length is the number of distinct lexemes. Query stopwords
(English and Malay) are dropped; the index keeps them.

**Ties.** Equal fused scores are common (ranks 1+2 against 2+1). The tie-break order is BM25 score, then
dense similarity, then chunk id.

## Tenant isolation

- Every statement has `organization_id = <tenant>` in its WHERE clause, on both the chunk and its
  document, so the filter applies **before** ranking.
- BM25 corpus statistics are per tenant as well, so another organisation's documents do not even change
  the scores.
- Dense search sets `hnsw.iterative_scan = relaxed_order` (pgvector 0.8). The HNSW scan then continues
  until k rows pass the filter, and an outer query restores the exact order.
- Connections are read-only (`default_transaction_read_only`). The backend owns every write.
- Only documents with status `Ready` are searched.

## Reranking and duplicate removal

After retrieval, the top **20** candidates are reordered by **bge-reranker-v2-m3**. This is a multilingual
cross-encoder that reads the question and the passage together. It runs locally with onnxruntime, int8
by default (`AI_RERANKER_VARIANT=fp32` switches to fp32). `rerank: false` skips it.

Two steps follow the reranker:
- **Near-duplicates** are dropped: word 3-shingle Jaccard ≥ 0.85, for example the same paragraph
  repeated on every page.
- **Passages per document** are capped at 3, so one long document cannot crowd out other evidence.

**Provenance.** BAAI publishes only safetensors, which need PyTorch to run. The ONNX graph is the
`onnx-community` export, pinned by revision and SHA-256. The tokenizer comes from the official BAAI
repository. `scripts/reranker_parity.py` compared both against the official weights run with PyTorch:

| Variant | Max score difference from the official model | Pair orderings kept | Time per pair (host CPU) |
|---|---|---|---|
| fp32 | 0.00000 | 4/4 | 257 ms |
| int8 (default) | 0.040 | 4/4 | 39 ms |

The `/ai/v1/embeddings/status` endpoint also reports `reranker_state`. While the reranker loads, reranked
searches return 503.

## Measured (generated: `docs/evaluation/retrieval-smoke.md`)

On 38 questions over the 32 synthetic documents (document-level ranks). The evaluation ran **inside the AI
service container** (see "Platform note" below):

| Method | hit@1 | hit@3 | hit@5 | MRR | Time per search |
|---|---|---|---|---|---|
| Dense | 87% | 97% | 100% | 0.926 | 13 ms |
| Keyword (BM25) | 84% | 97% | 97% | 0.908 | 7 ms |
| Hybrid | 87% | 97% | 97% | 0.923 | 12 ms |
| **Hybrid + rerank (int8, default)** | 87% | **100%** | **100%** | **0.934** | 3.7 s in the evaluation run; 1.5–1.8 s measured on the live API |
| Hybrid + rerank (fp32) | 87% | 100% | 100% | 0.934 | 9.5 s |

Times exclude query embedding.

- Hybrid fixes the identifier questions: transactions reach 100% hit@1, against 91% for dense.
- Reranking puts the right document in the **top 3 for every question**. It does not raise hit@1.
- The English question answered by the Malay policy rises from rank 11 (hybrid) to rank 2.
- int8 and fp32 give identical results here, so int8 (2.6x faster) is the default.
- Still weak:
  - The Malay bank-charges question ranks the Malay timing-differences policy first.
  - "Past case of …" questions rank the related *policy* first and the case second. The investigation
    flow (week 6) asks for historical cases with `document_types: ["HistoricalCase"]` rather than
    relying on wording.
- This is a small corpus, and nothing was tuned on these questions.

**Platform note.** The first run of this evaluation was on the macOS host and reported 89% hit@1 for the
reranker (Malay 3/3). Inside the Linux container, the same int8 model scored the same pairs about 0.02
differently, because quantised kernels differ by platform. That is enough to flip close rankings, so
those host numbers did not describe the deployed service. The evaluation now runs in the container.

The reranker costs seconds per search on CPU. That is acceptable for investigating an exception, and
too slow for type-ahead, which should use `rerank: false`.
