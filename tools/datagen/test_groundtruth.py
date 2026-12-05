"""Ground truth must agree with the CSV files it describes, or every later metric is wrong."""

import csv
import json
from decimal import Decimal
from pathlib import Path

import pytest

import datagen


def read(path: Path) -> list[dict[str, str]]:
    with path.open(newline="", encoding="utf-8") as f:
        return list(csv.DictReader(f))


def bank_amount(row: dict[str, str]) -> Decimal:
    return Decimal(row["Credit"] or 0) - Decimal(row["Debit"] or 0)


def cashbook_amount(row: dict[str, str]) -> Decimal:
    return Decimal(row["Receipt"] or 0) - Decimal(row["Payment"] or 0)


@pytest.fixture(scope="module")
def out(tmp_path_factory) -> Path:
    path = tmp_path_factory.mktemp("dataset")
    datagen.main(["--seed", "11", "--events", "3000", "--out", str(path)])
    return path


@pytest.fixture(scope="module")
def data(out):
    gt = out / "ground-truth"
    return {
        "bank": read(out / "bank-statements" / "synthetic_bank_statement.csv"),
        "cashbook": read(out / "cashbook" / "synthetic_cashbook.csv"),
        "matches": read(gt / "expected_matches.csv"),
        "bank_labels": read(gt / "bank_labels.csv"),
        "cb_labels": read(gt / "cashbook_labels.csv"),
        "summary": json.loads((gt / "summary.json").read_text()),
    }


def rows(cell: str) -> list[int]:
    return [int(x) for x in cell.split("|") if x]


def test_every_row_is_labelled_exactly_once(data):
    assert [int(r["row_number"]) for r in data["bank_labels"]] == list(range(1, len(data["bank"]) + 1))
    assert [int(r["row_number"]) for r in data["cb_labels"]] == list(range(1, len(data["cashbook"]) + 1))


def test_expected_matches_point_at_rows_with_equal_amounts(data):
    for m in data["matches"]:
        b = data["bank"][int(m["bank_row"]) - 1]
        assert bank_amount(b) == Decimal(m["amount"])
        for c in rows(m["cashbook_rows"]):
            assert cashbook_amount(data["cashbook"][c - 1]) == Decimal(m["amount"])


def test_expected_match_metadata_agrees_with_files(data):
    for m in data["matches"]:
        b = data["bank"][int(m["bank_row"]) - 1]
        c = data["cashbook"][rows(m["cashbook_rows"])[0] - 1]
        b_date = datagen.date(*map(int, reversed(b["Date"].split("/"))))
        c_date = datagen.date.fromisoformat(c["Date"])
        assert (b_date - c_date).days == int(m["date_diff_days"])
        same_ref = bool(b["Reference"]) and b["Reference"] == c["Reference"]
        assert same_ref == (m["reference_equal"] == "true")


def test_matched_labels_and_expected_matches_are_consistent(data):
    matched_bank = {int(r["row_number"]) for r in data["bank_labels"] if r["expected_status"] == "MATCHED"}
    matched_cb = {int(r["row_number"]) for r in data["cb_labels"] if r["expected_status"] == "MATCHED"}
    match_bank = [int(m["bank_row"]) for m in data["matches"]]
    match_cb_first = [rows(m["cashbook_rows"])[0] for m in data["matches"]]

    assert len(match_bank) == len(set(match_bank)), "a bank row may appear in only one expected match"
    assert set(match_bank) == matched_bank
    assert set(match_cb_first) == matched_cb


def test_unmatched_rows_always_carry_an_exception_type(data):
    for r in data["bank_labels"] + data["cb_labels"]:
        assert (r["expected_status"] == "UNMATCHED") == bool(r["exception_type"]), r


def test_amount_mismatch_rows_really_differ_and_point_at_each_other(data):
    bank = [r for r in data["bank_labels"] if r["exception_type"] == "AMOUNT_MISMATCH"]
    assert bank
    for r in bank:
        (c_row,) = rows(r["counterpart_cashbook_rows"])
        cb_label = data["cb_labels"][c_row - 1]
        assert cb_label["exception_type"] == "AMOUNT_MISMATCH"
        assert int(cb_label["counterpart_bank_row"]) == int(r["row_number"])
        b_amt = bank_amount(data["bank"][int(r["row_number"]) - 1])
        assert b_amt != cashbook_amount(data["cashbook"][c_row - 1])


def test_duplicate_posting_one_copy_matches_one_is_flagged(data):
    dups = [m for m in data["matches"] if m["scenario"] == "duplicate_posting"]
    assert dups
    for m in dups:
        first, second = rows(m["cashbook_rows"])
        assert data["cb_labels"][first - 1]["expected_status"] == "MATCHED"
        assert data["cb_labels"][second - 1]["exception_type"] == "DUPLICATE_POSTING"
        assert data["cashbook"][first - 1]["Voucher No"] != data["cashbook"][second - 1]["Voucher No"]


def test_cashbook_only_split_into_cheques_and_deposits(data):
    types = {r["exception_type"] for r in data["cb_labels"] if r["scenario"] == "cashbook_only"}
    assert types == {"OUTSTANDING_CHEQUE", "DEPOSIT_IN_TRANSIT"}


def test_ambiguous_candidates_count_is_correct(data):
    by_amount: dict[Decimal, list[tuple[int, datagen.date]]] = {}
    for i, c in enumerate(data["cashbook"], start=1):
        by_amount.setdefault(cashbook_amount(c), []).append((i, datagen.date.fromisoformat(c["Date"])))
    for m in data["matches"][:500]:
        b = data["bank"][int(m["bank_row"]) - 1]
        b_date = datagen.date(*map(int, reversed(b["Date"].split("/"))))
        own = set(rows(m["cashbook_rows"]))
        expected = sum(1 for i, d in by_amount.get(Decimal(m["amount"]), [])
                       if i not in own and abs((d - b_date).days) <= 5)
        assert int(m["ambiguous_candidates"]) == expected


def test_summary_hashes_match_files(data, out):
    from groundtruth import sha256
    for f in data["summary"]["files"].values():
        assert sha256(out / f["path"]) == f["sha256"]
    assert data["summary"]["expected_matches"] == len(data["matches"])


def test_output_is_byte_identical_for_the_same_seed(out, tmp_path):
    datagen.main(["--seed", "11", "--events", "3000", "--out", str(tmp_path)])
    for rel in ["bank-statements/synthetic_bank_statement.csv", "cashbook/synthetic_cashbook.csv",
                "ground-truth/expected_matches.csv", "ground-truth/bank_labels.csv",
                "ground-truth/cashbook_labels.csv", "ground-truth/summary.json"]:
        assert (out / rel).read_bytes() == (tmp_path / rel).read_bytes(), rel
