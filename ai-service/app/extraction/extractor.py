"""Turn an uploaded file into structured text blocks with page and section metadata.

Extracted text is *data*: nothing here interprets instructions found in documents (proposal section 14,
prompt injection). Limits bound the work a hostile file can cause.
"""

from __future__ import annotations

import io
import re
import zipfile
from collections import Counter
from dataclasses import dataclass, field
from typing import Literal

from docx import Document as DocxDocument
from docx.table import Table
from docx.text.paragraph import Paragraph
from pypdf import PdfReader
from pypdf.errors import PdfReadError

MAX_PAGES = 500
MAX_CHARS = 2_000_000
MAX_DOCX_UNCOMPRESSED = 50 * 1024 * 1024

BlockKind = Literal["heading", "paragraph", "table"]


@dataclass(frozen=True)
class Block:
    text: str
    kind: BlockKind
    page: int | None = None
    section: str | None = None


@dataclass
class ExtractedDocument:
    blocks: list[Block]
    page_count: int | None
    warnings: list[str] = field(default_factory=list)

    @property
    def char_count(self) -> int:
        return sum(len(b.text) for b in self.blocks)


class ExtractionError(ValueError):
    """The file cannot be turned into text. The message is safe to show to users."""


def extract(data: bytes, file_name: str) -> ExtractedDocument:
    ext = file_name.rsplit(".", 1)[-1].lower() if "." in file_name else ""
    if ext == "pdf":
        doc = _pdf(data)
    elif ext == "docx":
        doc = _docx(data)
    elif ext in ("txt", "md"):
        doc = _text(data, markdown=ext == "md")
    else:
        raise ExtractionError(f"Unsupported file type: .{ext}")

    if not any(b.text.strip() for b in doc.blocks):
        raise ExtractionError(
            "No text could be extracted. Scanned (image-only) documents need OCR, which is not supported yet."
        )
    if doc.char_count > MAX_CHARS:
        raise ExtractionError(f"The document has more than {MAX_CHARS:,} characters of text.")
    return doc


# --- text / markdown -------------------------------------------------------------------------------------

_MD_HEADING = re.compile(r"^\s{0,3}(#{1,6})\s+(.+?)\s*#*\s*$")


def _text(data: bytes, markdown: bool) -> ExtractedDocument:
    try:
        text = data.decode("utf-8-sig")
    except UnicodeDecodeError as e:
        raise ExtractionError("The text file is not valid UTF-8.") from e

    blocks: list[Block] = []
    section: str | None = None
    for para in _paragraphs(text):
        heading = _MD_HEADING.match(para) if markdown else None
        if heading and "\n" not in para:
            section = heading.group(2).strip()
            blocks.append(Block(section, "heading", section=section))
        elif markdown and _is_md_table(para):
            blocks.append(Block(_md_table_text(para), "table", section=section))
        else:
            blocks.append(Block(_join_lines(para), "paragraph", section=section))
    return ExtractedDocument(blocks, page_count=None)


def _paragraphs(text: str) -> list[str]:
    return [p.strip() for p in re.split(r"\n\s*\n", text.replace("\r\n", "\n")) if p.strip()]


def _is_md_table(para: str) -> bool:
    lines = para.splitlines()
    return len(lines) >= 2 and all(line.strip().startswith("|") for line in lines)


def _md_table_text(para: str) -> str:
    rows = []
    for line in para.splitlines():
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        if all(re.fullmatch(r":?-{2,}:?", c) for c in cells if c):
            continue  # separator row
        rows.append(" | ".join(cells))
    return "\n".join(rows)


# --- docx ------------------------------------------------------------------------------------------------


def _docx(data: bytes) -> ExtractedDocument:
    try:
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            if sum(i.file_size for i in z.infolist()) > MAX_DOCX_UNCOMPRESSED:
                raise ExtractionError("The Word document expands to more than 50 MB.")
        document = DocxDocument(io.BytesIO(data))
    except ExtractionError:
        raise
    except Exception as e:  # python-docx raises several types for corrupt files
        raise ExtractionError("The Word document could not be read.") from e

    blocks: list[Block] = []
    section: str | None = None
    for item in document.iter_inner_content():
        if isinstance(item, Paragraph):
            text = item.text.strip()
            if not text:
                continue
            style = (item.style.name if item.style is not None else "") or ""
            if style.startswith("Heading") or style == "Title":
                section = text
                blocks.append(Block(text, "heading", section=section))
            else:
                blocks.append(Block(text, "paragraph", section=section))
        elif isinstance(item, Table):
            rows = [" | ".join(c.text.strip() for c in row.cells) for row in item.rows]
            text = "\n".join(r for r in rows if r.replace("|", "").strip())
            if text:
                blocks.append(Block(text, "table", section=section))
    return ExtractedDocument(blocks, page_count=None)


# --- pdf -------------------------------------------------------------------------------------------------

_PAGE_NUMBER = re.compile(r"^\s*(page\s+\d+(\s+of\s+\d+)?|halaman\s+\d+(\s+daripada\s+\d+)?|\d+\s*/\s*\d+|-?\s*\d+\s*-?)\s*$",
                          re.IGNORECASE)
_NUMBERED_HEADING = re.compile(r"^(\d+(\.\d+)*\.?|[A-Z]\.)\s+[A-Z][^.!?]{1,80}$")


def _pdf(data: bytes) -> ExtractedDocument:
    try:
        reader = PdfReader(io.BytesIO(data))
        if reader.is_encrypted:
            raise ExtractionError("The PDF is password-protected.")
        if len(reader.pages) > MAX_PAGES:
            raise ExtractionError(f"The PDF has more than {MAX_PAGES} pages.")
        pages = [(page.extract_text() or "") for page in reader.pages]
    except ExtractionError:
        raise
    except (PdfReadError, ValueError, KeyError, TypeError) as e:
        raise ExtractionError("The PDF could not be read.") from e

    warnings: list[str] = []
    repeated = _repeated_lines(pages)
    if repeated:
        warnings.append(f"Removed {len(repeated)} repeated header/footer line(s).")
    empty = [i + 1 for i, p in enumerate(pages) if not p.strip()]
    if empty and len(empty) < len(pages):
        warnings.append(f"No text on page(s) {', '.join(map(str, empty[:20]))}: possibly scanned images.")

    blocks: list[Block] = []
    section: str | None = None
    for number, raw in enumerate(pages, start=1):
        lines = [ln for ln in raw.splitlines() if ln.strip() not in repeated and not _PAGE_NUMBER.match(ln)]
        for para in _pdf_paragraphs(lines):
            if _looks_like_heading(para):
                section = para
                blocks.append(Block(para, "heading", page=number, section=section))
            else:
                blocks.append(Block(para, "paragraph", page=number, section=section))
    return ExtractedDocument(blocks, page_count=len(pages), warnings=warnings)


HEADER_FOOTER_LINES = 2


def _repeated_lines(pages: list[str]) -> set[str]:
    """Running headers and footers: the same line at the top or bottom of at least half of the pages
    (and at least three). Only the first and last two lines of a page are candidates, and full sentences
    are never candidates (headers and footers are labels, not prose), so repeated body text survives."""
    if len(pages) < 3:
        return set()

    def edges(page: str) -> set[str]:
        lines = [x.strip() for x in page.splitlines() if x.strip()]
        candidates = lines[:HEADER_FOOTER_LINES] + lines[-HEADER_FOOTER_LINES:]
        return {ln for ln in candidates if not (len(ln) > 60 and ln.endswith((".", "!", "?")))}

    counts = Counter(line for page in pages for line in edges(page))
    return {ln for ln, n in counts.items() if n >= max(3, len(pages) / 2)}


def _pdf_paragraphs(lines: list[str]) -> list[str]:
    """PDF text arrives line by line. A blank line, a heading or a short line ending a sentence closes a paragraph."""
    paras: list[str] = []
    current: list[str] = []

    def flush() -> None:
        if current:
            paras.append(_join_lines("\n".join(current)))
            current.clear()

    for line in lines:
        stripped = line.strip()
        if not stripped:
            flush()
        elif _looks_like_heading(stripped):
            flush()
            paras.append(stripped)
        else:
            current.append(stripped)
            if stripped.endswith((".", ":", "?", "!")) and len(stripped) < 60:
                flush()
    flush()
    return paras


def _looks_like_heading(text: str) -> bool:
    if len(text) > 90 or "\n" in text or text.endswith((".", ",", ";")):
        return False
    return bool(_NUMBERED_HEADING.match(text)) or (text.isupper() and len(text.split()) <= 10 and any(c.isalpha() for c in text))


def _join_lines(text: str) -> str:
    """Join wrapped lines; repair words split with a hyphen at a line end ("recon-\\nciliation")."""
    text = re.sub(r"(\w)-\n(\w)", r"\1\2", text)
    text = re.sub(r"\s*\n\s*", " ", text)
    return re.sub(r"[ \t]{2,}", " ", text).strip()
