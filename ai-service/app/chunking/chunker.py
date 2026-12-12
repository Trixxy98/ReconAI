"""Split extracted blocks into retrieval chunks.

Rules, in order of importance:
1. A chunk never crosses a section boundary, so a citation points at one section.
2. Tables stay whole when they fit; a long table is split by rows, never mid-row.
3. Paragraphs are packed up to ``max_chars``; a longer paragraph is split at sentence ends,
   then at word boundaries as a last resort.
4. Consecutive chunks of the same section share up to ``overlap_chars`` of trailing sentences, so a fact
   that straddles a split is still found whole in one chunk.

Sizes are in characters (deterministic and model-independent). 1,200 characters is roughly 250-350
tokens for English or Malay, well inside bge-m3's 8,192-token window and small enough to keep chunks
on one topic.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field

from app.extraction.extractor import Block, ExtractedDocument

CHUNKER_VERSION = 1


@dataclass(frozen=True)
class ChunkingOptions:
    max_chars: int = 1200
    overlap_chars: int = 200
    min_chars: int = 40  # smaller fragments are merged into a neighbour of the same section


@dataclass
class Chunk:
    index: int
    text: str
    section_title: str | None
    page_number: int | None
    page_end: int | None
    kinds: list[str] = field(default_factory=list)

    @property
    def char_count(self) -> int:
        return len(self.text)

    def metadata(self) -> dict:
        return {
            "page_end": self.page_end,
            "kinds": sorted(set(self.kinds)),
            "char_count": self.char_count,
            "chunker_version": CHUNKER_VERSION,
        }


_SENTENCE_END = re.compile(r"(?<=[.!?])\s+(?=[\"'(\[]?[A-Z0-9])")


def chunk(doc: ExtractedDocument, options: ChunkingOptions | None = None) -> list[Chunk]:
    o = options or ChunkingOptions()
    chunks: list[Chunk] = []

    for section, blocks in _by_section(doc.blocks):
        pieces: list[tuple[str, Block]] = []
        for b in blocks:
            if b.kind == "heading":
                continue  # the title travels as section_title, not as body text
            limit = o.max_chars
            parts = _split_table(b.text, limit) if b.kind == "table" else _split_text(b.text, limit)
            pieces.extend((p, b) for p in parts)
        if not pieces and blocks:
            # A section with only a heading still deserves to be findable.
            pieces = [(blocks[0].text, blocks[0])]
        chunks.extend(_pack(pieces, section, o))

    chunks = _merge_tiny(chunks, o)
    for i, c in enumerate(chunks):
        c.index = i
    return chunks


def _by_section(blocks: list[Block]) -> list[tuple[str | None, list[Block]]]:
    groups: list[tuple[str | None, list[Block]]] = []
    for b in blocks:
        starts_new = b.kind == "heading" or not groups or groups[-1][0] != b.section
        if starts_new:
            groups.append((b.section, [b]))
        else:
            groups[-1][1].append(b)
    return groups


def _pack(pieces: list[tuple[str, Block]], section: str | None, o: ChunkingOptions) -> list[Chunk]:
    out: list[Chunk] = []
    texts: list[str] = []
    sources: list[Block] = []

    def emit() -> None:
        if not texts:
            return
        pages = [b.page for b in sources if b.page is not None]
        out.append(Chunk(0, "\n\n".join(texts), section, min(pages, default=None), max(pages, default=None),
                         [b.kind for b in sources]))

    for text, block in pieces:
        size = sum(len(t) for t in texts) + 2 * len(texts)
        if texts and size + len(text) > o.max_chars:
            emit()
            carry = _tail(texts[-1], o.overlap_chars) if block.kind != "table" and sources[-1].kind != "table" else ""
            texts, sources = ([carry], [sources[-1]]) if carry else ([], [])
        texts.append(text)
        sources.append(block)
    emit()
    return out


def _tail(text: str, budget: int) -> str:
    """Trailing whole sentences of ``text`` within ``budget`` characters (may be empty)."""
    if budget <= 0:
        return ""
    sentences = _SENTENCE_END.split(text)
    kept: list[str] = []
    for s in reversed(sentences):
        if sum(len(k) + 1 for k in kept) + len(s) > budget:
            break
        kept.insert(0, s)
    # Overlap must not repeat the whole previous piece.
    return " ".join(kept) if kept and len(kept) < len(sentences) else ""


def _split_text(text: str, limit: int) -> list[str]:
    if len(text) <= limit:
        return [text]
    parts: list[str] = []
    current = ""
    for sentence in _SENTENCE_END.split(text):
        for piece in _split_words(sentence, limit) if len(sentence) > limit else [sentence]:
            if current and len(current) + 1 + len(piece) > limit:
                parts.append(current)
                current = piece
            else:
                current = f"{current} {piece}".strip()
    if current:
        parts.append(current)
    return parts


def _split_words(text: str, limit: int) -> list[str]:
    parts: list[str] = []
    current = ""
    for word in text.split():
        if current and len(current) + 1 + len(word) > limit:
            parts.append(current)
            current = word
        else:
            current = f"{current} {word}".strip()
    if current:
        parts.append(current)
    return [p[:limit] for p in parts]  # a single "word" longer than the limit is cut


def _split_table(text: str, limit: int) -> list[str]:
    """Split by rows; the first row (header) is repeated on every part so each part is self-explanatory."""
    rows = text.split("\n")
    if len(text) <= limit or len(rows) < 2:
        return _split_text(text, limit) if len(text) > limit else [text]
    header, body = rows[0], rows[1:]
    parts: list[str] = []
    current = [header]
    for row in body:
        if len(current) > 1 and sum(len(r) + 1 for r in current) + len(row) > limit:
            parts.append("\n".join(current))
            current = [header]
        current.append(row[: limit - len(header) - 1])
    parts.append("\n".join(current))
    return parts


def _merge_tiny(chunks: list[Chunk], o: ChunkingOptions) -> list[Chunk]:
    merged: list[Chunk] = []
    for c in chunks:
        prev = merged[-1] if merged else None
        if (prev and c.char_count < o.min_chars and prev.section_title == c.section_title
                and prev.char_count + c.char_count + 2 <= o.max_chars):
            prev.text = f"{prev.text}\n\n{c.text}"
            prev.page_end = c.page_end if c.page_end is not None else prev.page_end
            prev.kinds.extend(c.kinds)
        else:
            merged.append(c)
    return merged
