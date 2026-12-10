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

`status` starts as `Uploaded`. Extraction, chunking and embedding (week 4, days 2–4) move it through
`Processing` to `Ready` or `Failed` (with `processingError`).
