"""Synthetic bank statement + cashbook generator for ReconAI.

Every record is fictional. Each generated *event* is one real-world money movement and a scenario
describing how it shows up (or fails to show up) on each side. Scenarios mirror proposal section 17:
exact matches, different descriptions, date differences, bank charges, missing ledger entries,
duplicates, incorrect amounts and missing references.

The two output files deliberately use different layouts, as real banks and ledgers do, so the
import/normalisation step has real work to do:

  bank statement : Date(DD/MM/YYYY), Description, Reference, Debit, Credit, Balance
  cashbook       : Date(YYYY-MM-DD), Voucher No, Description, Reference, Receipt, Payment

Run:  python3 tools/datagen/datagen.py --seed 42
"""

from __future__ import annotations

import argparse
import csv
import itertools
import random
from collections import Counter
from dataclasses import dataclass, field
from datetime import date, timedelta
from decimal import ROUND_HALF_UP, Decimal
from pathlib import Path

import groundtruth

CENT = Decimal("0.01")

# Fictional counterparties: (full legal name, short name used by bookkeepers, bank-truncated name)
COUNTERPARTIES = [
    ("ABC Enterprise", "ABC ENT", "ABC ENTERPRISE"),
    ("XYZ Trading Sdn Bhd", "XYZ TRADING", "XYZ TRADING SDN BH"),
    ("Mutiara Logistik Sdn Bhd", "MUTIARA LOG", "MUTIARA LOGISTIK"),
    ("Sinar Jaya Hardware", "SINAR JAYA", "SINAR JAYA HARDWAR"),
    ("Pelangi Office Supplies", "PELANGI OFFICE", "PELANGI OFFICE SUP"),
    ("Teratai Catering Services", "TERATAI CATERING", "TERATAI CATERING S"),
    ("Kenanga Digital Solutions", "KENANGA DIGITAL", "KENANGA DIGITAL SO"),
    ("Bukit Indah Properties", "BUKIT INDAH", "BUKIT INDAH PROPER"),
    ("Cahaya Electrical Works", "CAHAYA ELEC", "CAHAYA ELECTRICAL"),
    ("Delima Packaging Sdn Bhd", "DELIMA PACK", "DELIMA PACKAGING S"),
    ("Embun Pagi Bakery", "EMBUN PAGI", "EMBUN PAGI BAKERY"),
    ("Gemilang Auto Parts", "GEMILANG AUTO", "GEMILANG AUTO PART"),
    ("Harmoni Cleaning Services", "HARMONI CLEAN", "HARMONI CLEANING S"),
    ("Intan Printing Press", "INTAN PRINT", "INTAN PRINTING PRE"),
    ("Jasmin Textiles Sdn Bhd", "JASMIN TEXT", "JASMIN TEXTILES SD"),
    ("Kasturi Engineering", "KASTURI ENG", "KASTURI ENGINEERIN"),
    ("Lestari Agro Supplies", "LESTARI AGRO", "LESTARI AGRO SUPPL"),
    ("Mawar Travel & Tours", "MAWAR TRAVEL", "MAWAR TRAVEL TOURS"),
    ("Nusantara Freight Sdn Bhd", "NUSANTARA FRT", "NUSANTARA FREIGHT"),
    ("Orkid Medical Supplies", "ORKID MEDICAL", "ORKID MEDICAL SUPP"),
    ("Permata IT Services", "PERMATA IT", "PERMATA IT SERVICE"),
    ("Qaseh Furniture Trading", "QASEH FURN", "QASEH FURNITURE TR"),
    ("Rimba Timber Products", "RIMBA TIMBER", "RIMBA TIMBER PRODU"),
    ("Seri Murni Food Industries", "SERI MURNI", "SERI MURNI FOOD IN"),
    ("Tiara Security Services", "TIARA SECURITY", "TIARA SECURITY SER"),
    ("Utama Steel Fabricators", "UTAMA STEEL", "UTAMA STEEL FABRIC"),
    ("Wira Courier Express", "WIRA COURIER", "WIRA COURIER EXPRE"),
    ("Zamrud Consulting Group", "ZAMRUD CONSULT", "ZAMRUD CONSULTING"),
]

# scenario -> relative weight (per event)
SCENARIO_WEIGHTS: dict[str, float] = {
    "exact": 45,              # same date, amount and reference on both sides
    "description_differs": 20,  # same amount/date, descriptions worded differently
    "date_lag": 12,           # timing difference: bank clears 1-5 days after the ledger entry
    "missing_reference": 8,   # reference absent on one side
    "amount_mismatch": 2,     # data-entry error in the cashbook (transposed digits, typo)
    "duplicate_posting": 1.5, # cashbook posted twice, bank once
    "bank_charge": 4,         # bank-only fee not yet recorded in the cashbook
    "bank_only": 3,           # missing ledger entry (direct debit, interest, unidentified credit)
    "cashbook_only": 4.5,     # outstanding cheque / deposit in transit at period end
}


_uids = itertools.count(1)


@dataclass
class Row:
    date: date
    amount: Decimal  # signed: + money in, - money out
    description: str
    reference: str = ""
    # Internal identity so ground truth can find this row after the writers sort the files.
    # Excluded from equality: a duplicate posting is two rows with equal content.
    uid: int = field(default_factory=lambda: next(_uids), compare=False, repr=False)


@dataclass
class Event:
    event_id: str
    scenario: str
    bank: list[Row] = field(default_factory=list)
    cashbook: list[Row] = field(default_factory=list)


@dataclass(frozen=True)
class Config:
    seed: int = 42
    events: int = 5200
    start: date = date(2026, 7, 1)
    end: date = date(2026, 12, 31)
    opening_balance: Decimal | None = None  # None = smallest round figure keeping balance >= RM50k


def money(x: float | Decimal) -> Decimal:
    return Decimal(str(x)).quantize(CENT, rounding=ROUND_HALF_UP)


class Generator:
    def __init__(self, cfg: Config):
        self.cfg = cfg
        self.rng = random.Random(cfg.seed)
        self.days = (cfg.end - cfg.start).days
        self._inv = 10000
        self._chq = 300000

    # ---- primitives -------------------------------------------------------------------------
    def _date(self, max_offset_from_end: int = 0) -> date:
        return self.cfg.start + timedelta(days=self.rng.randint(0, self.days - max_offset_from_end))

    def _amount(self) -> Decimal:
        # log-uniform between RM50 and RM80,000; ~15% are round figures
        value = 10 ** self.rng.uniform(1.7, 4.9)
        if self.rng.random() < 0.15:
            return money(round(value, -2) or 100)
        return money(value)

    def _invoice_ref(self) -> str:
        self._inv += self.rng.randint(1, 3)
        return f"INV-2026-{self._inv:05d}"

    def _cheque_no(self) -> str:
        self._chq += 1
        return f"{self._chq:06d}"

    # ---- one normal money movement ---------------------------------------------------------
    def _movement(self) -> tuple[Row, Row, tuple[str, str, str]]:
        counterparty = self.rng.choice(COUNTERPARTIES)
        full, _short, bank_name = counterparty
        d = self._date(max_offset_from_end=6)
        amount = self._amount()
        ref = self._invoice_ref()
        is_receipt = self.rng.random() < 0.5
        ddmmyy = d.strftime("%d%m%y")

        if is_receipt:
            bank_desc = self.rng.choice([
                f"IBG CR {bank_name}", f"DUITNOW CR {bank_name}", f"TRF {bank_name} {ddmmyy}", "CHQ DEP",
            ])
            cb_desc = f"Receipt from {full} {ref}"
            signed = amount
        else:
            bank_desc = self.rng.choice([
                f"IBG DR {bank_name}", f"FPX DR {bank_name}", f"TRF TO {bank_name}", f"JOMPAY {bank_name}",
            ])
            cb_desc = f"Payment to {full} {ref}"
            signed = -amount

        bank = Row(d, signed, bank_desc[:40], ref)
        cb = Row(d, signed, cb_desc, ref)
        return bank, cb, counterparty

    # ---- scenarios -------------------------------------------------------------------------
    def _build(self, scenario: str, event_id: str) -> Event:
        ev = Event(event_id, scenario)
        rng = self.rng

        if scenario in ("bank_charge", "bank_only"):
            ev.bank.append(self._bank_only_row(scenario))
            return ev

        if scenario == "cashbook_only":
            ev.cashbook.append(self._cashbook_only_row())
            return ev

        bank, cb, (_, short, _) = self._movement()

        if scenario == "description_differs":
            # e.g. bank "TRF ABC ENTERPRISE 151026" vs cashbook "PAYMENT - ABC ENT" (proposal use case 1)
            cb.description = f"PAYMENT - {short}" if cb.amount < 0 else f"RCPT - {short}"
            bank.reference = rng.choice(["", bank.date.strftime("%d%m%y")])
        elif scenario == "date_lag":
            bank.date = cb.date + timedelta(days=rng.randint(1, 5))
        elif scenario == "missing_reference":
            if rng.random() < 0.5:
                bank.reference = ""
            else:
                cb.reference = ""
        elif scenario == "amount_mismatch":
            cb.amount = self._typo(cb.amount)
        elif scenario == "duplicate_posting":
            ev.cashbook.append(Row(cb.date, cb.amount, cb.description, cb.reference))

        ev.bank.append(bank)
        ev.cashbook.insert(0, cb)
        return ev

    def _typo(self, amount: Decimal) -> Decimal:
        sign = -1 if amount < 0 else 1
        digits = list(f"{abs(amount):.2f}".replace(".", ""))
        candidates = [i for i in range(len(digits) - 1) if digits[i] != digits[i + 1]]
        if candidates and self.rng.random() < 0.6:  # transposition, the classic bookkeeping error
            i = self.rng.choice(candidates)
            digits[i], digits[i + 1] = digits[i + 1], digits[i]
            wrong = Decimal("".join(digits)) / 100
        else:
            wrong = abs(amount) + self.rng.choice([Decimal("0.10"), Decimal("1.00"), Decimal("10.00")])
        return money(wrong) * sign

    def _bank_only_row(self, scenario: str) -> Row:
        d = self._date()
        if scenario == "bank_charge":
            desc, amt = self.rng.choice([
                ("SERVICE CHG", self.rng.choice(["5.00", "10.00", "15.00"])),
                ("IBG CHARGES", "0.10"),
                ("CHQ BOOK FEE", "12.00"),
                ("ACCOUNT MAINTENANCE FEE", "10.00"),
                ("STAMP DUTY", self.rng.choice(["0.15", "0.50", "10.00"])),
            ])
            return Row(d, -Decimal(amt), desc)
        bank_name = self.rng.choice(COUNTERPARTIES)[2]
        kind = self.rng.random()
        if kind < 0.35:
            return Row(d, money(self.rng.uniform(20, 400)), "INTEREST CR")
        if kind < 0.7:
            return Row(d, -self._amount(), f"DIRECT DEBIT {bank_name}"[:40], f"DD{self.rng.randint(100000, 999999)}")
        return Row(d, self._amount(), f"IBG CR UNKNOWN {self.rng.randint(1000, 9999)}")

    def _cashbook_only_row(self) -> Row:
        full = self.rng.choice(COUNTERPARTIES)[0]
        # Recorded in the last days of the period, not yet cleared by the bank.
        d = self.cfg.end - timedelta(days=self.rng.randint(0, 4))
        if self.rng.random() < 0.6:
            chq = self._cheque_no()
            return Row(d, -self._amount(), f"Cheque {chq} to {full}", f"CHQ{chq}")
        return Row(d, self._amount(), f"Deposit in transit - {full}", self._invoice_ref())

    # ---- public ----------------------------------------------------------------------------
    def generate(self) -> list[Event]:
        names = list(SCENARIO_WEIGHTS)
        weights = list(SCENARIO_WEIGHTS.values())
        return [
            self._build(self.rng.choices(names, weights)[0], f"EV-{i:05d}")
            for i in range(1, self.cfg.events + 1)
        ]


# ---- writers ---------------------------------------------------------------------------------
MIN_BALANCE = Decimal(50000)


def bank_rows(events: list[Event]) -> list[Row]:
    return sorted((r for e in events for r in e.bank), key=lambda r: (r.date, r.description))


def auto_opening_balance(events: list[Event]) -> Decimal:
    """Smallest multiple of RM10,000 that keeps the running balance at or above MIN_BALANCE."""
    running = lowest = Decimal(0)
    for r in bank_rows(events):
        running += r.amount
        lowest = min(lowest, running)
    needed = MIN_BALANCE - lowest
    return (needed / 10000).to_integral_value(rounding="ROUND_CEILING") * 10000


@dataclass
class Written:
    """Where each generated row landed. Row numbers are 1-based data rows (header excluded),
    the same convention the backend stores as SourceRowNumber on import."""

    row_numbers: dict[int, int]  # Row.uid -> row number
    closing_balance: Decimal | None = None
    vouchers: dict[int, str] = field(default_factory=dict)  # cashbook only: Row.uid -> voucher no


def write_bank_statement(events: list[Event], path: Path, opening: Decimal) -> Written:
    rows = bank_rows(events)
    numbers: dict[int, int] = {}
    balance = opening
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["Date", "Description", "Reference", "Debit", "Credit", "Balance"])
        for n, r in enumerate(rows, start=1):
            numbers[r.uid] = n
            balance += r.amount
            w.writerow([
                r.date.strftime("%d/%m/%Y"), r.description, r.reference,
                f"{-r.amount:.2f}" if r.amount < 0 else "",
                f"{r.amount:.2f}" if r.amount > 0 else "",
                f"{balance:.2f}",
            ])
    return Written(numbers, closing_balance=balance)


def write_cashbook(events: list[Event], path: Path) -> Written:
    rows = sorted((r for e in events for r in e.cashbook), key=lambda r: (r.date, r.description))
    path.parent.mkdir(parents=True, exist_ok=True)
    out = Written({})
    pv = orr = 0
    with path.open("w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["Date", "Voucher No", "Description", "Reference", "Receipt", "Payment"])
        for n, r in enumerate(rows, start=1):
            if r.amount < 0:
                pv += 1
                voucher = f"PV-{pv:05d}"
            else:
                orr += 1
                voucher = f"OR-{orr:05d}"
            out.row_numbers[r.uid] = n
            out.vouchers[r.uid] = voucher
            w.writerow([
                r.date.isoformat(), voucher, r.description, r.reference,
                f"{r.amount:.2f}" if r.amount > 0 else "",
                f"{-r.amount:.2f}" if r.amount < 0 else "",
            ])
    return out


def main(argv: list[str] | None = None) -> None:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--seed", type=int, default=42)
    p.add_argument("--events", type=int, default=5200)
    p.add_argument("--start", type=date.fromisoformat, default=date(2026, 7, 1))
    p.add_argument("--end", type=date.fromisoformat, default=date(2026, 12, 31))
    p.add_argument("--opening-balance", type=Decimal, default=None, help="default: auto")
    p.add_argument("--out", type=Path, default=Path(__file__).resolve().parents[2] / "datasets")
    a = p.parse_args(argv)

    cfg = Config(a.seed, a.events, a.start, a.end, None if a.opening_balance is None else money(a.opening_balance))
    events = Generator(cfg).generate()
    opening = cfg.opening_balance if cfg.opening_balance is not None else auto_opening_balance(events)

    bank_path = a.out / "bank-statements" / "synthetic_bank_statement.csv"
    cb_path = a.out / "cashbook" / "synthetic_cashbook.csv"
    bank_written = write_bank_statement(events, bank_path, opening)
    cb_written = write_cashbook(events, cb_path)
    closing = bank_written.closing_balance
    assert closing is not None

    gt = groundtruth.build(events, bank_written, cb_written)
    summary_path = groundtruth.write(gt, a.out, cfg, opening, closing, bank_path, cb_path)

    counts = Counter(e.scenario for e in events)
    print(f"seed={cfg.seed} period={cfg.start}..{cfg.end}")
    print(f"bank rows     : {len(bank_written.row_numbers):>6}  -> {bank_path}")
    print(f"cashbook rows : {len(cb_written.row_numbers):>6}  -> {cb_path}")
    print(f"opening / closing bank balance: {opening:,.2f} / {closing:,.2f}")
    for name in SCENARIO_WEIGHTS:
        print(f"  {name:<20} {counts[name]:>5}")
    ambiguous = sum(1 for m in gt.matches if m.ambiguous_candidates)
    print(f"ground truth  : {len(gt.matches)} expected matches ({ambiguous} ambiguous) -> {summary_path.parent}")


if __name__ == "__main__":
    main()
