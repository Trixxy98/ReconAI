import csv
from datetime import date
from decimal import Decimal

import pytest

from datagen import (
    MIN_BALANCE,
    SCENARIO_WEIGHTS,
    Config,
    Generator,
    auto_opening_balance,
    write_bank_statement,
    write_cashbook,
)

CFG = Config(seed=7, events=3000)


@pytest.fixture(scope="module")
def events():
    return Generator(CFG).generate()


def by(events, scenario):
    return [e for e in events if e.scenario == scenario]


def test_same_seed_is_reproducible():
    a = Generator(Config(seed=1, events=200)).generate()
    b = Generator(Config(seed=1, events=200)).generate()
    assert a == b
    assert a != Generator(Config(seed=2, events=200)).generate()


def test_every_scenario_appears(events):
    assert {e.scenario for e in events} == set(SCENARIO_WEIGHTS)


def test_amounts_are_two_decimal_places_and_non_zero(events):
    for e in events:
        for r in e.bank + e.cashbook:
            assert r.amount == r.amount.quantize(Decimal("0.01"))
            assert r.amount != 0


def test_all_dates_inside_period(events):
    for e in events:
        for r in e.bank + e.cashbook:
            assert CFG.start <= r.date <= CFG.end


@pytest.mark.parametrize("scenario", ["exact", "description_differs", "date_lag", "missing_reference"])
def test_matchable_scenarios_have_one_row_each_side_with_equal_amount(events, scenario):
    for e in by(events, scenario):
        assert len(e.bank) == 1 and len(e.cashbook) == 1
        assert e.bank[0].amount == e.cashbook[0].amount


def test_exact_matches_share_date_and_reference(events):
    for e in by(events, "exact"):
        assert e.bank[0].date == e.cashbook[0].date
        assert e.bank[0].reference == e.cashbook[0].reference != ""


def test_description_differs_really_differs(events):
    for e in by(events, "description_differs"):
        assert e.bank[0].description.upper() != e.cashbook[0].description.upper()
        assert e.cashbook[0].description.startswith(("PAYMENT - ", "RCPT - "))


def test_date_lag_bank_clears_after_ledger(events):
    for e in by(events, "date_lag"):
        assert 1 <= (e.bank[0].date - e.cashbook[0].date).days <= 5


def test_missing_reference_blanks_exactly_one_side(events):
    for e in by(events, "missing_reference"):
        assert (e.bank[0].reference == "") != (e.cashbook[0].reference == "")


def test_amount_mismatch_keeps_sign_but_changes_value(events):
    for e in by(events, "amount_mismatch"):
        b, c = e.bank[0].amount, e.cashbook[0].amount
        assert b != c and (b > 0) == (c > 0)


def test_duplicate_posting_has_two_identical_cashbook_rows(events):
    for e in by(events, "duplicate_posting"):
        assert len(e.bank) == 1 and len(e.cashbook) == 2
        assert e.cashbook[0] == e.cashbook[1]


@pytest.mark.parametrize("scenario", ["bank_charge", "bank_only"])
def test_bank_only_scenarios(events, scenario):
    for e in by(events, scenario):
        assert len(e.bank) == 1 and e.cashbook == []


def test_bank_charges_are_small_debits(events):
    for e in by(events, "bank_charge"):
        assert Decimal(-50) <= e.bank[0].amount < 0


def test_cashbook_only_items_sit_at_period_end(events):
    for e in by(events, "cashbook_only"):
        assert e.bank == [] and len(e.cashbook) == 1
        assert (CFG.end - e.cashbook[0].date).days <= 4


def test_bank_csv_running_balance_is_consistent(events, tmp_path):
    opening = auto_opening_balance(events)
    written = write_bank_statement(events, tmp_path / "bank.csv", opening)
    closing = written.closing_balance

    with (tmp_path / "bank.csv").open() as f:
        rows = list(csv.DictReader(f))
    balance = opening
    for r in rows:
        debit, credit = Decimal(r["Debit"] or 0), Decimal(r["Credit"] or 0)
        assert (debit == 0) != (credit == 0), "exactly one of debit/credit must be set"
        balance += credit - debit
        assert Decimal(r["Balance"]) == balance
        assert balance >= MIN_BALANCE
    assert balance == closing
    assert len(rows) == sum(len(e.bank) for e in events)


def test_cashbook_csv_layout_and_vouchers(events, tmp_path):
    write_cashbook(events, tmp_path / "cb.csv")
    with (tmp_path / "cb.csv").open() as f:
        rows = list(csv.DictReader(f))
    assert len(rows) == sum(len(e.cashbook) for e in events)
    vouchers = [r["Voucher No"] for r in rows]
    assert len(set(vouchers)) == len(vouchers)
    for r in rows:
        date.fromisoformat(r["Date"])
        assert r["Voucher No"].startswith("PV-" if r["Payment"] else "OR-")
