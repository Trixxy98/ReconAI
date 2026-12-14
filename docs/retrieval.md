# Retrieval

AI service, `app/retrieval/search.py`, endpoint `POST /ai/v1/retrieval/search`. Internal only: the
backend sends `X-Internal-Api-Key` and the organisation from the user's JWT as `X-Organization-Id`.

```json
{"query": "How much did Orkid Medical Supplies pay for INV-2026-12522?", "top_k": 8,
 "mode": "hybrid", "document_types": ["RemittanceAdvice", "Receipt"]}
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

## Measured (generated: `docs/evaluation/retrieval-smoke.md`)

On 38 questions over the 32 synthetic documents:

| Questions | Dense hit@1 | Keyword hit@1 | Hybrid hit@1 |
|---|---|---|---|
| All | 87% | 84% | 87% |
| Transactions (identifiers, amounts) | 91% | 100% | **100%** |
| Policies | 91% | 73% | 82% |
| Malay questions (3) | 100% | 33% | 67% |

- Hybrid fixes the identifier questions.
- Hybrid costs some accuracy where keywords cannot help: a Malay question about an English policy, or
  the reverse. The question "When is an outstanding cheque treated as stale?" falls to rank 11, because
  the answer is in the Malay policy.
- Policies and historical cases on the same topic still compete.
- These are the target of the day 2 reranker. This is a small corpus, and the rules were not tuned on
  these questions.

A search takes about 80 ms in Docker (embedding included).
