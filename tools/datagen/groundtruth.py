"""Ground-truth export: the answer key used to score the matching engine (week 3) and, later,
the AI investigation (weeks 6 and 8).

All row references are 1-based data-row numbers in the generated CSVs (header excluded).

Files written to <out>/ground-truth/:

  expected_matches.csv  one line per pair the deterministic engine SHOULD match
  bank_labels.csv       every bank row: expected status + exception type
  cashbook_labels.csv   every cashbook row: expected status + exception type
  summary.json          seed, file hashes, counts (ties the labels to the exact CSVs)

Scoring rules (see docs/datasets.md):
  * duplicate_posting: matching the bank row to EITHER cashbook copy is correct; the other copy must
    stay unmatched. expected_matches lists both copies in cashbook_rows ("12|13").
  * amount_mismatch: the rows describe the same real payment but the amounts differ, so an
    exact-amount engine must NOT match them. They are exceptions for investigation, not matches.
"""

from __future__ import annotations

import csv
import hashlib
import json
from collections import Counter, defaultdict
from dataclasses import dataclass
from decimal import Decimal
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from datagen import Config, Event, Written

MATCHABLE = {"exact", "description_differs", "date_lag", "missing_reference", "duplicate_posting"}
AMBIGUITY_WINDOW_DAYS = 5

MATCHED = "MATCHED"
UNMATCHED = "UNMATCHED"


@dataclass
class BankLabel:
    row_number: int
    event_id: str
    scenario: str
    expected_status: str
    exception_type: str = ""
    counterpart_cashbook_rows: str = ""


@dataclass
class CashbookLabel:
    row_number: int
    voucher_no: str
    event_id: str
    scenario: str
    expected_status: str
    exception_type: str = ""
    counterpart_bank_row: str = ""


@dataclass
class ExpectedMatch:
    bank_row: int
    cashbook_rows: str  # pipe-separated acceptable rows
    event_id: str
    scenario: str
    amount: Decimal
    date_diff_days: int
    reference_equal: bool
    ambiguous_candidates: int  # other cashbook rows with the same amount within the window


@dataclass
class GroundTruth:
    bank: list[BankLabel]
    cashbook: list[CashbookLabel]
    matches: list[ExpectedMatch]


def _cashbook_exception(scenario: str, reference: str) -> str:
    if scenario == "cashbook_only":
        return "OUTSTANDING_CHEQUE" if reference.startswith("CHQ") else "DEPOSIT_IN_TRANSIT"
    return {"amount_mismatch": "AMOUNT_MISMATCH", "duplicate_posting": "DUPLICATE_POSTING"}.get(scenario, "")


BANK_EXCEPTIONS = {
    "bank_charge": "BANK_CHARGE",
    "bank_only": "MISSING_LEDGER_ENTRY",
    "amount_mismatch": "AMOUNT_MISMATCH",
}


def build(events: list[Event], bank: Written, cashbook: Written) -> GroundTruth:
    bank_labels: list[BankLabel] = []
    cb_labels: list[CashbookLabel] = []
    matches: list[ExpectedMatch] = []

    # amount -> [(date, row)] over the whole cashbook, for the ambiguity count
    cb_by_amount: dict[Decimal, list[tuple]] = defaultdict(list)
    for e in events:
        for r in e.cashbook:
            cb_by_amount[r.amount].append((r.date, cashbook.row_numbers[r.uid]))

    for e in events:
        b_rows = [bank.row_numbers[r.uid] for r in e.bank]
        c_rows = sorted(cashbook.row_numbers[r.uid] for r in e.cashbook)
        matchable = e.scenario in MATCHABLE

        for r in e.bank:
            bank_labels.append(BankLabel(
                bank.row_numbers[r.uid], e.event_id, e.scenario,
                MATCHED if matchable else UNMATCHED,
                BANK_EXCEPTIONS.get(e.scenario, ""),
                "|".join(map(str, c_rows)),
            ))

        for r in e.cashbook:
            row = cashbook.row_numbers[r.uid]
            # For a duplicate posting, the first copy is the canonical match; the second is the duplicate.
            is_dup_copy = e.scenario == "duplicate_posting" and row != c_rows[0]
            status = MATCHED if matchable and not is_dup_copy else UNMATCHED
            exception = _cashbook_exception(e.scenario, r.reference)
            if e.scenario == "duplicate_posting" and not is_dup_copy:
                exception = ""
            cb_labels.append(CashbookLabel(
                row, cashbook.vouchers[r.uid], e.event_id, e.scenario, status, exception,
                "|".join(map(str, b_rows)),
            ))

        if matchable:
            b, c = e.bank[0], e.cashbook[0]
            ambiguous = sum(
                1 for d, row in cb_by_amount[b.amount]
                if row not in c_rows and abs((d - b.date).days) <= AMBIGUITY_WINDOW_DAYS
            )
            matches.append(ExpectedMatch(
                b_rows[0], "|".join(map(str, c_rows)), e.event_id, e.scenario, b.amount,
                (b.date - c.date).days, bool(b.reference) and b.reference == c.reference, ambiguous,
            ))

    bank_labels.sort(key=lambda x: x.row_number)
    cb_labels.sort(key=lambda x: x.row_number)
    matches.sort(key=lambda x: x.bank_row)
    return GroundTruth(bank_labels, cb_labels, matches)


def _write_csv(path: Path, rows: list, header: list[str]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(header)
        for r in rows:
            w.writerow([_fmt(getattr(r, h)) for h in header])


def _fmt(v: object) -> str:
    if isinstance(v, bool):
        return "true" if v else "false"
    if isinstance(v, Decimal):
        return f"{v:.2f}"
    return str(v)


def _counts(items) -> dict[str, int]:
    """Counter sorted by key, so summary.json is byte-identical across runs."""
    return dict(sorted(Counter(items).items()))


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def write(gt: GroundTruth, out: Path, cfg: Config, opening: Decimal, closing: Decimal,
          bank_csv: Path, cashbook_csv: Path) -> Path:
    folder = out / "ground-truth"
    _write_csv(folder / "expected_matches.csv", gt.matches,
               ["bank_row", "cashbook_rows", "event_id", "scenario", "amount",
                "date_diff_days", "reference_equal", "ambiguous_candidates"])
    _write_csv(folder / "bank_labels.csv", gt.bank,
               ["row_number", "event_id", "scenario", "expected_status", "exception_type",
                "counterpart_cashbook_rows"])
    _write_csv(folder / "cashbook_labels.csv", gt.cashbook,
               ["row_number", "voucher_no", "event_id", "scenario", "expected_status", "exception_type",
                "counterpart_bank_row"])

    summary = {
        "generator": {"seed": cfg.seed, "events": cfg.events,
                      "period_start": cfg.start.isoformat(), "period_end": cfg.end.isoformat()},
        "files": {
            "bank_statement": {"path": bank_csv.relative_to(out).as_posix(), "sha256": sha256(bank_csv),
                               "rows": len(gt.bank)},
            "cashbook": {"path": cashbook_csv.relative_to(out).as_posix(), "sha256": sha256(cashbook_csv),
                         "rows": len(gt.cashbook)},
        },
        "bank_balance": {"opening": f"{opening:.2f}", "closing": f"{closing:.2f}"},
        "expected_matches": len(gt.matches),
        "ambiguous_expected_matches": sum(1 for m in gt.matches if m.ambiguous_candidates),
        "events_by_scenario": _counts(
            scenario for scenario, _ in {(lbl.scenario, lbl.event_id) for lbl in [*gt.bank, *gt.cashbook]}
        ),
        "bank_status": _counts(lbl.expected_status for lbl in gt.bank),
        "cashbook_status": _counts(lbl.expected_status for lbl in gt.cashbook),
        "exceptions": _counts(lbl.exception_type for lbl in [*gt.bank, *gt.cashbook] if lbl.exception_type),
    }
    path = folder / "summary.json"
    path.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    return path
