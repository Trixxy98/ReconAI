"""Assemble a bounded evidence context from retrieved passages.

Each passage becomes a *source* with a short id (S1, S2, ...). The LLM (week 5 day 4) may only cite these
ids, and citations are checked against them afterwards. Passages are wrapped as untrusted data:
document text can contain anything, including text written to look like instructions, so it is
delimited, attribute values are escaped, and anything that could close the delimiter is defused.
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from uuid import UUID

from app.retrieval.search import Hit

MAX_CONTEXT_CHARS = 12_000  # about 3,000 tokens: room for 8-10 passages of 1,200 characters
MIN_PASSAGE_CHARS = 200  # a passage cut shorter than this is left out instead

_CONTROL = re.compile(r"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]")
_TAG = re.compile(r"<\s*/?\s*(source|sources|records?|evidence|system|instructions?)\b", re.IGNORECASE)


@dataclass(frozen=True)
class Source:
    id: str
    chunk_id: UUID
    document_id: UUID
    file_name: str
    document_type: str
    page_number: int | None
    section_title: str | None
    text: str
    relevance: float | None  # reranker score in [0, 1] when reranked
    truncated: bool = False

    def citation(self) -> str:
        """Human-readable reference, e.g. 'POL-01-bank-charges.md, p. 2, section "2. Charges up to RM50"'."""
        parts = [self.file_name]
        if self.page_number is not None:
            parts.append(f"p. {self.page_number}")
        if self.section_title:
            parts.append(f'section "{self.section_title}"')
        return ", ".join(parts)


@dataclass(frozen=True)
class EvidenceContext:
    sources: list[Source]
    text: str
    omitted: int  # passages left out because the budget was full

    def source_ids(self) -> set[str]:
        return {s.id for s in self.sources}


def clean(text: str) -> str:
    """Remove control characters and defuse anything that looks like one of our delimiters."""
    text = _CONTROL.sub("", text)
    return _TAG.sub(lambda m: m.group(0).replace("<", "‹"), text)


def _attr(value: object) -> str:
    return clean(str(value)).replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;").replace(">", "&gt;")


def assemble(hits: list[Hit], max_chars: int = MAX_CONTEXT_CHARS) -> EvidenceContext:
    """Keep passages in relevance order until the budget is used. A passage that does not fit is cut at a
    sentence end if enough of it remains; otherwise it is left out. Nothing is reordered or rewritten."""
    sources: list[Source] = []
    blocks: list[str] = []
    used = 0
    omitted = 0
    for hit in hits:
        body = clean(hit.text).strip()
        header = _header(len(sources) + 1, hit)
        room = max_chars - used - len(header) - len("\n</source>\n")
        truncated = False
        if len(body) > room:
            cut = _cut(body, room)
            if cut is None:
                omitted += 1
                continue
            body, truncated = cut, True
        source = Source(
            id=f"S{len(sources) + 1}", chunk_id=hit.chunk_id, document_id=hit.document_id, file_name=hit.file_name,
            document_type=hit.document_type, page_number=hit.page_number, section_title=hit.section_title,
            text=body, relevance=hit.rerank_score, truncated=truncated,
        )
        block = f"{header}{body}\n</source>\n"
        sources.append(source)
        blocks.append(block)
        used += len(block)
    return EvidenceContext(sources, "".join(blocks), omitted)


def _header(n: int, hit: Hit) -> str:
    attrs = [f'id="S{n}"', f'document="{_attr(hit.file_name)}"', f'type="{_attr(hit.document_type)}"']
    if hit.page_number is not None:
        attrs.append(f'page="{hit.page_number}"')
    if hit.section_title:
        attrs.append(f'section="{_attr(hit.section_title)}"')
    return f"<source {' '.join(attrs)}>\n"


def _cut(body: str, room: int) -> str | None:
    if room < MIN_PASSAGE_CHARS:
        return None
    head = body[:room]
    end = max(head.rfind(". "), head.rfind(".\n"))
    head = head[: end + 1] if end >= MIN_PASSAGE_CHARS else head[: head.rfind(" ")] if " " in head else head
    return head + " [...]" if len(head) + 6 <= room else head
