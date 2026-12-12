import io
import re
import uuid
import zipfile
from itertools import pairwise

import pytest
from docx import Document as DocxDocument
from fastapi.testclient import TestClient
from fpdf import FPDF
from pypdf import PdfReader, PdfWriter

from app.chunking.chunker import ChunkingOptions, chunk
from app.extraction.extractor import Block, ExtractedDocument, ExtractionError, extract
from app.main import create_app

KEY = "test-internal-key-0123456789abcdef"

POLICY_SENTENCES = [
    "Bank service charges below RM50 are recorded monthly as a cashbook adjustment.",
    "The finance officer prepares the adjustment and the finance manager approves it.",
    "Charges above RM50 require a copy of the bank advice before they are recorded.",
    "Interest credited by the bank is recorded on the date shown in the statement.",
]


# --- fixtures: documents built in code -------------------------------------------------------------------


def make_pdf(pages: int = 3, with_header: bool = True, encrypt: bool = False) -> bytes:
    pdf = FPDF()
    pdf.set_auto_page_break(False)
    pdf.set_font("Helvetica", size=11)
    for n in range(1, pages + 1):
        pdf.add_page()
        if with_header:
            pdf.cell(0, 8, "Demo Trading Sdn Bhd - Internal Policy", new_x="LMARGIN", new_y="NEXT")
        pdf.cell(0, 10, f"{n}. BANK CHARGES SECTION {n}", new_x="LMARGIN", new_y="NEXT")
        for s in POLICY_SENTENCES:
            pdf.multi_cell(0, 6, f"{s} (Page {n})")
            pdf.ln(3)
        pdf.multi_cell(0, 6, "Every month the officer checks the reconciliation of the main operating account.")
        pdf.set_y(-20)
        pdf.cell(0, 8, f"Page {n} of {pages}")
    data = bytes(pdf.output())
    if not encrypt:
        return data
    writer = PdfWriter(clone_from=PdfReader(io.BytesIO(data)))
    writer.encrypt("secret")
    out = io.BytesIO()
    writer.write(out)
    return out.getvalue()


def make_docx() -> bytes:
    d = DocxDocument()
    d.add_heading("Bank charges policy", level=1)
    for s in POLICY_SENTENCES[:2]:
        d.add_paragraph(s)
    d.add_heading("Approval limits", level=2)
    t = d.add_table(rows=3, cols=2)
    for r, (a, b) in enumerate([("Amount", "Approver"), ("Up to RM5,000", "Finance manager"), ("Above RM5,000", "Director")]):
        t.cell(r, 0).text, t.cell(r, 1).text = a, b
    out = io.BytesIO()
    d.save(out)
    return out.getvalue()


MARKDOWN = """# Remittance advice

From Embun Pagi Bakery. Payment of RM1,734.85 for invoice INV-2026-13632.

## Breakdown

| Invoice | Amount |
|---|---|
| INV-2026-13632 | 1,734.85 |

## Notes

Paid by cheque deposit on 1 July 2026.
"""


# --- extraction ------------------------------------------------------------------------------------------


def test_pdf_pages_sections_and_cleanup():
    doc = extract(make_pdf(pages=4), "policy.pdf")
    assert doc.page_count == 4
    text = " ".join(b.text for b in doc.blocks)
    assert "Demo Trading Sdn Bhd - Internal Policy" not in text, "repeated header should be removed"
    assert not re.search(r"Page \d of 4", text), "page footers should be removed"
    assert "Removed 1 repeated header/footer line(s)." in doc.warnings
    # A body sentence that repeats on every page is content, not a footer, and must survive.
    assert text.count("Every month the officer checks the reconciliation") == 4
    headings = [b for b in doc.blocks if b.kind == "heading"]
    assert [h.text for h in headings] == [f"{n}. BANK CHARGES SECTION {n}" for n in range(1, 5)]
    para = next(b for b in doc.blocks if "service charges below RM50" in b.text and b.page == 3)
    assert para.section == "3. BANK CHARGES SECTION 3"


def test_pdf_wrapped_lines_and_hyphenation_are_joined():
    pdf = FPDF()
    pdf.add_page()
    pdf.set_font("Helvetica", size=11)
    pdf.multi_cell(40, 6, "The monthly bank recon-\nciliation is reviewed by the finance manager before closing.")
    doc = extract(bytes(pdf.output()), "x.pdf")
    joined = " ".join(b.text for b in doc.blocks)
    assert "reconciliation" in joined
    assert "\n" not in joined


def test_docx_headings_paragraphs_and_tables():
    doc = extract(make_docx(), "policy.docx")
    kinds = [(b.kind, b.section) for b in doc.blocks]
    assert ("heading", "Bank charges policy") in kinds
    table = next(b for b in doc.blocks if b.kind == "table")
    assert table.section == "Approval limits"
    assert table.text.splitlines() == ["Amount | Approver", "Up to RM5,000 | Finance manager", "Above RM5,000 | Director"]


def test_markdown_sections_and_tables():
    doc = extract(MARKDOWN.encode(), "advice.md")
    assert [b.text for b in doc.blocks if b.kind == "heading"] == ["Remittance advice", "Breakdown", "Notes"]
    table = next(b for b in doc.blocks if b.kind == "table")
    assert table.text == "Invoice | Amount\nINV-2026-13632 | 1,734.85"
    assert table.section == "Breakdown"


def test_plain_text_hash_lines_are_not_headings():
    doc = extract(b"# not a heading in txt\n\nBody text.", "notes.txt")
    assert all(b.kind == "paragraph" for b in doc.blocks)


@pytest.mark.parametrize(
    ("data", "name", "message"),
    [
        (make_pdf(encrypt=True), "locked.pdf", "password"),
        (b"%PDF-1.7 garbage", "broken.pdf", "could not be read"),
        (b"PK\x03\x04 not a zip", "broken.docx", "could not be read"),
        (b"\xff\xfe\x00", "bad.txt", "UTF-8"),
        (b"   \n\n  ", "blank.txt", "No text"),
        (b"x", "file.exe", "Unsupported"),
    ],
)
def test_unreadable_files_raise_user_safe_errors(data, name, message):
    with pytest.raises(ExtractionError, match=message):
        extract(data, name)


def test_image_only_pdf_is_reported_as_needing_ocr():
    pdf = FPDF()
    pdf.add_page()
    pdf.rect(10, 10, 50, 50, style="F")  # a drawing, no text
    with pytest.raises(ExtractionError, match="OCR"):
        extract(bytes(pdf.output()), "scan.pdf")


def test_docx_zip_bomb_is_refused():
    out = io.BytesIO()
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("word/document.xml", "a" * (60 * 1024 * 1024))
    with pytest.raises(ExtractionError, match="50 MB"):
        extract(out.getvalue(), "bomb.docx")


# --- chunking --------------------------------------------------------------------------------------------


def long_doc() -> ExtractedDocument:
    blocks: list[Block] = []
    for s in range(3):
        title = f"Section {s}"
        blocks.append(Block(title, "heading", page=s + 1, section=title))
        for p in range(6):
            sentences = " ".join(f"Sentence {s}.{p}.{k} explains reconciliation rule number {k} in detail." for k in range(6))
            blocks.append(Block(sentences, "paragraph", page=s + 1, section=title))
    return ExtractedDocument(blocks, page_count=3)


def test_chunks_respect_size_and_never_cross_sections():
    o = ChunkingOptions(max_chars=600, overlap_chars=120)
    chunks = chunk(long_doc(), o)
    assert len(chunks) > 3
    assert all(c.char_count <= o.max_chars for c in chunks)
    for c in chunks:
        sections_mentioned = set(re.findall(r"Sentence (\d)\.", c.text))
        assert sections_mentioned == {c.section_title[-1]}, "a chunk mixes sections"
    assert [c.index for c in chunks] == list(range(len(chunks)))


def test_no_text_is_lost():
    doc = long_doc()
    chunks = chunk(doc, ChunkingOptions(max_chars=500, overlap_chars=100))
    all_text = " ".join(c.text for c in chunks)
    for b in doc.blocks:
        if b.kind == "paragraph":
            for sentence in re.findall(r"Sentence [\d.]+ [^.]+\.", b.text):
                assert sentence in all_text


def test_neighbouring_chunks_overlap_within_a_section():
    chunks = chunk(long_doc(), ChunkingOptions(max_chars=600, overlap_chars=150))
    same_section = [(a, b) for a, b in pairwise(chunks) if a.section_title == b.section_title]
    assert same_section
    for a, b in same_section:
        first_sentence_of_b = re.match(r"Sentence [\d.]+ [^.]+\.", b.text).group(0)
        assert first_sentence_of_b in a.text, "the next chunk should start with the tail of the previous one"


def test_long_table_is_split_by_rows_with_header_repeated():
    rows = ["Invoice | Amount"] + [f"INV-2026-{n:05d} | {n * 10:,}.00" for n in range(200)]
    doc = ExtractedDocument([Block("\n".join(rows), "table", section="Breakdown")], page_count=None)
    chunks = chunk(doc, ChunkingOptions(max_chars=400))
    assert len(chunks) > 1
    for c in chunks:
        assert c.text.startswith("Invoice | Amount\n")
        assert all(" | " in line for line in c.text.splitlines()), "rows must not be cut"
    body = [ln for c in chunks for ln in c.text.splitlines()[1:]]
    assert body == rows[1:]


def test_one_enormous_word_is_still_bounded():
    doc = ExtractedDocument([Block("x" * 5000, "paragraph")], page_count=None)
    assert all(c.char_count <= 1200 for c in chunk(doc))


def test_pdf_chunks_carry_page_numbers_and_are_deterministic():
    doc = extract(make_pdf(pages=3), "policy.pdf")
    a, b = chunk(doc), chunk(doc)
    assert [(c.text, c.page_number) for c in a] == [(c.text, c.page_number) for c in b]
    assert {c.page_number for c in a} == {1, 2, 3}
    assert all(c.section_title for c in a)


# --- endpoint --------------------------------------------------------------------------------------------

client = TestClient(create_app())


def call(data: bytes, name: str, key: str | None = KEY):
    headers = {"X-Organization-Id": str(uuid.uuid4()), "Content-Type": "application/octet-stream"}
    if key:
        headers["X-Internal-Api-Key"] = key
    return client.post("/ai/v1/documents/extract", params={"file_name": name}, content=data, headers=headers)


def test_extract_endpoint_returns_chunks():
    r = call(MARKDOWN.encode(), "advice.md")
    assert r.status_code == 200
    body = r.json()
    assert body["chunker_version"] == 1
    assert [c["section_title"] for c in body["chunks"]] == ["Remittance advice", "Breakdown", "Notes"]


def test_extract_endpoint_requires_internal_key_and_maps_errors():
    assert call(MARKDOWN.encode(), "advice.md", key=None).status_code == 401
    assert call(b"%PDF-broken", "x.pdf").status_code == 422
