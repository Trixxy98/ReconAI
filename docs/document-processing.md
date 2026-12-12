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

## Endpoint

`POST /ai/v1/documents/extract?file_name=policy.pdf`
- The body is the raw file, up to 20 MB.
- It is internal: the caller must send `X-Internal-Api-Key` and `X-Organization-Id`.
- It returns the chunks and **stores nothing**. Day 4 adds ingestion, which stores chunks and
  embeddings in `document_chunks`.
