"""Supporting documents must agree with the dataset rows they claim to describe."""

import csv
import re
from decimal import Decimal
from pathlib import Path

import pytest

import docgen

DATASETS = Path(__file__).resolve().parents[2] / "datasets"


@pytest.fixture(scope="module")
def generated():
    return docgen.generate(DATASETS, seed=42)


@pytest.fixture(scope="module")
def rows():
    _, bank, cashbook, _ = docgen.load(DATASETS)
    return bank, cashbook


def amounts(text: str) -> set[Decimal]:
    return {Decimal(a.replace(",", "")) for a in re.findall(r"RM([\d,]+\.\d{2})", text)}


def test_generation_is_deterministic(generated):
    again = docgen.generate(DATASETS, seed=42)
    assert [(d.path, d.text) for d in generated[0]] == [(d.path, d.text) for d in again[0]]
    assert generated[1] == again[1]


def test_paths_are_unique_and_every_query_points_at_a_document(generated):
    docs, queries, _ = generated
    paths = [d.path for d in docs]
    assert len(paths) == len(set(paths))
    assert {q.expected_file for q in queries} <= set(paths)
    assert {q.language for q in queries} == {"en", "ms"}


def test_amount_mismatch_documents_state_the_bank_amount_not_the_cashbook_amount(generated, rows):
    bank, cashbook = rows
    mismatches = [d for d in generated[0] if d.scenario == "amount_mismatch"]
    assert len(mismatches) == 10
    for d in mismatches:
        b, c = bank[int(d.bank_rows)], cashbook[int(d.cashbook_rows)]
        assert b.amount != c.amount
        assert amounts(d.text) == {abs(b.amount)}, d.path
        assert c.reference in d.text  # the invoice ties the document to the cashbook entry


def test_documents_tied_to_bank_rows_quote_their_amount_and_date(generated, rows):
    bank, _ = rows
    for d in generated[0]:
        if not d.bank_rows:
            continue
        b = bank[int(d.bank_rows)]
        assert abs(b.amount) in amounts(d.text), d.path
        assert f"{b.date:%d/%m/%Y}" in d.text, d.path


def test_document_types_are_ones_the_backend_accepts(generated):
    accepted = {"Policy", "Receipt", "RemittanceAdvice", "Invoice", "BankStatement", "HistoricalCase", "Other"}
    assert {d.document_type for d in generated[0]} <= accepted


def test_written_files_match_the_manifest(tmp_path, generated):
    docs, queries, meta = generated
    docgen.write(tmp_path, docs, queries, meta)
    with open(tmp_path / "manifest.csv", newline="") as f:
        manifest = list(csv.DictReader(f))
    assert [m["file"] for m in manifest] == [d.path for d in docs]
    assert all((tmp_path / m["file"]).read_text(encoding="utf-8") for m in manifest)
