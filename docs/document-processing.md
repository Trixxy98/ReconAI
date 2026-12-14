# Document processing: extraction and chunking

AI service, `app/extraction` and `app/chunking`. Everything runs locally; no document text leaves the
machine. Extracted text is treated as **data**: nothing in it is followed as an instruction.

## Extraction

| Format | Library | Structure kept |
|---|---|---|
| PDF | pypdf | page number per block; headings (numbered `1.2 Title`, or short ALL-CAPS lines) |
| DOCX | python-docx | `Heading n` / `Title` styles as sections; tables as `cell | cell` rows |
| MD | built-in | `#` headings as sections; pipe tables as rows |
| TXT | built-in | paragraphs (blank-line separated) |

PDF clean-up:
- Running headers and footers are removed: a line that sits in the top or bottom two lines of at least
  half of the pages (and at least three pages). Full sentences are never removed, so a body sentence that
  repeats on every page survives.
- Page numbers (`Page 3 of 10`, `Halaman 3`, `3/10`, `- 3 -`) are removed.
- Wrapped lines are joined, and words hyphenated at a line end are repaired (`recon-` + `ciliation`).

Refused with a message that is safe to show users (HTTP 422):
- password-protected PDF
- corrupt file
- invalid UTF-8
- a PDF with no text at all (scanned images need OCR, which is not supported yet)
- more than 500 pages
- more than 2,000,000 characters
- a DOCX that expands to more than 50 MB (zip bomb)

PDFs where only some pages have no text produce a warning listing those pages.

## Chunking (`CHUNKER_VERSION = 1`)

Default sizes: up to **1,200 characters** per chunk, about 250–350 tokens. bge-m3 accepts 8,192 tokens,
so the limit exists to keep each chunk on one topic, not because of the model.

1. A chunk never crosses a section, so a citation points at one section.
2. Tables stay whole when they fit. A long table is split between rows, with the header row repeated in
   each part.
3. Paragraphs are packed together up to the limit. A longer paragraph is split at sentence ends, and
   at word boundaries only as a last resort.
4. Within a section, each chunk starts with up to 200 characters of whole sentences from the end of the
   previous one. A fact that straddles a split is still found whole.
5. Fragments under 40 characters are merged into the previous chunk of the same section.

Each chunk carries `section_title`, `page_number`, `page_end` and metadata (`kinds`, `char_count`,
`chunker_version`). The result is deterministic: the same file always gives the same chunks.

## Embeddings

Model: **bge-m3** (BAAI, MIT licence), dense vectors, **1024 dimensions**, multilingual (English and Malay
in the same vector space). It runs on CPU inside the AI service with onnxruntime. No text is sent to a
cloud API.

- **Pinned and verified.** Revision `5617a9f` of `BAAI/bge-m3`. Each file's size and SHA-256 (or git
  object id for small files) is checked; a file that does not match is refused. Only the ONNX export is
  used, because the PyTorch checkpoint is a pickle that can run code when it is loaded.
- **Downloaded once.** About 2.3 GB (plus 0.6 GB for the int8 reranker, see `retrieval.md`), into the `models` Docker volume (`ai-service/.models` when run
  outside Docker, which is git-ignored). With `AI_EMBEDDING_ALLOW_DOWNLOAD=false` the service never
  downloads; copy the files in yourself.
- **Loaded in the background** at startup. `/health` is OK immediately. `GET /ai/v1/embeddings/status`
  reports `loading`, `ready` or `failed`, and `POST /ai/v1/embeddings` returns 503 with `Retry-After`
  until the model is ready.
- **Pooling.** The vector is the normalised `[CLS]` vector, which is bge-m3's dense output. A test checks
  this against the raw token outputs. Queries need no prefix.
- **Limits.** Up to 64 texts per call, 8,000 characters each. Input longer than 1,024 tokens is cut; the
  response lists which texts were cut (`truncated`). Chunks are about 350 tokens, so this does not
  normally happen.

Measured on an Apple Silicon laptop (CPU):

| Measure | Value |
|---|---|
| Model load (files already downloaded) | about 1 s |
| Embedding | about 130 ms per 1,000-character chunk |
| Memory in Docker | about 1.5 GB |

The real-model tests need the download, so they are skipped unless `RECONAI_MODEL_TESTS=1`:
1. pooling equals normalised `[CLS]`;
2. batching and padding do not change a vector;
3. a Malay translation scores above 0.8 cosine against the English sentence, and clearly above an
   unrelated one;
4. long input is cut and reported.

## Endpoints

`POST /ai/v1/documents/extract?file_name=policy.pdf`
- The body is the raw file, up to 20 MB.
- It is internal: the caller must send `X-Internal-Api-Key` and `X-Organization-Id`.
- It returns the chunks and **stores nothing**.

`POST /ai/v1/documents/ingest?file_name=…` performs extraction, chunking and embedding in one call. It
returns the chunks with their vectors and a `truncated` flag, and it stores nothing. It returns 503 while
the model loads and 422 for unreadable files. The backend calls it and stores the result (see
`api-documents.md`).

`POST /ai/v1/embeddings` with `{"texts": [...]}` returns `model`, `dimensions`, `embeddings` and
`truncated`. It is stateless and is used for chunks and for search queries. Day 4 adds ingestion, which stores chunks and
  embeddings in `document_chunks`.
