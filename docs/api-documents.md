# Documents API

Source documents for RAG (policies, remittance advice, receipts, invoices, historical cases). Files are
kept in **SeaweedFS**, a free self-hosted object store reached through the S3 protocol. Nothing is sent to
a cloud provider.

| Method | Path | Policy | Purpose |
|---|---|---|---|
| POST | `/api/v1/documents` | ManageDocuments (Admin, per proposal section 5) | Upload (multipart: `file`, `documentType`) |
| GET | `/api/v1/documents?type=&status=` | ReadRecords | List (latest 500) |
| GET | `/api/v1/documents/{id}` | ReadRecords | Metadata |
| GET | `/api/v1/documents/{id}/content` | ReadRecords | Download the original, always as an attachment |
| GET | `/api/v1/documents/{id}/chunks` | ReadRecords | Stored passages (text, section, page; never the vectors) |
| POST | `/api/v1/documents/{id}/reprocess` | ManageDocuments | Queue a Ready or Failed document again (202; 409 if already queued) |

`documentType`: `Policy`, `Receipt`, `RemittanceAdvice`, `Invoice`, `BankStatement`, `HistoricalCase`, `Other`.

## Upload rules

| Check | Result |
|---|---|
| Extension is `.pdf`, `.docx`, `.txt` or `.md` | otherwise 422 |
| The bytes match the extension: `%PDF-` header; a zip containing `word/document.xml`; valid UTF-8 without NUL bytes | otherwise 422 (a renamed file is caught) |
| 1 byte to 20 MB | otherwise 422 |
| Same SHA-256 already in this organisation | 409 with `existingDocumentId`; other organisations keep their own copy |
| Storage unreachable | 503; nothing is saved |

The server sets the content type; the client's `Content-Type` is ignored. The file name is reduced to a
safe base name (no paths or control characters).

## Storage layout and security

- Object key: `org/{organizationId}/{documentId}`. Ids only, no user-supplied text.
- The bucket is private. The S3 endpoint rejects requests without the key pair (`STORAGE_ACCESS_KEY` /
  `STORAGE_SECRET_KEY` in `.env`), and it listens on `127.0.0.1` only.
- Files are served only through the backend, after the tenant filter. Another organisation's document id
  returns 404. Responses carry `Content-Disposition: attachment` and `X-Content-Type-Options: nosniff`.
- The object is written before the database row; if the row fails to save, the object is deleted, so
  there are no orphans.
- Audit: `DocumentUploaded` (name, type, size, hash) and `DocumentDownloaded`.

## Processing

A background worker in the backend processes uploads one at a time. The worker is registered only when
`AiService:BaseUrl` and `AiService:InternalApiKey` are set; without them, uploads wait in `Uploaded`.

| Status | Meaning |
|---|---|
| `Uploaded` (shown as *Waiting*) | Queued. An upload wakes the worker at once; it also polls every 60 s |
| `Processing` | The AI service is extracting, chunking and embedding |
| `Ready` | Chunks and vectors stored; `chunkCount`, `pageCount` and `processedAt` are set |
| `Failed` | `processingError` says why (e.g. a password-protected PDF). Reprocess after fixing |

1. The worker reads the file from SeaweedFS and sends it to the AI service (`POST /ai/v1/documents/ingest`).
   The AI service extracts, chunks and embeds, and **stores nothing**.
2. The backend stores the chunks and their bge-m3 vectors in `document_chunks`. Every database write
   stays in the backend, behind its tenant checks. Reprocessing replaces the chunks; it never appends.
3. Each document runs in its own scope entered for the document's organisation (`BackgroundTenant`).
   That organisation applies only when there is no HTTP request, so a request can never borrow it.
   The only cross-tenant query lists ids of waiting documents.
4. Transient problems (AI service down, model still loading, storage down) put the document back in the
   queue and the worker waits 30 s. Unreadable files, missing stored files and wrong vector sizes fail
   permanently.
5. After a restart, documents left in `Processing` are queued again.
6. Audit actions: `DocumentProcessed` (chunk count, model, chunker version, warnings),
   `DocumentProcessingFailed` and `DocumentReprocessRequested`. Processing entries have no user, because
   the system performed them.

The worker assumes **one backend instance**. Running several instances would need row claiming
(`SELECT … FOR UPDATE SKIP LOCKED`).
