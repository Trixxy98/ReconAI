"""Synthetic supporting documents for ReconAI's evidence search (RAG).

Every document is fictional. Documents tied to transactions are built from the *generated dataset* (the
CSVs and ground-truth labels), so each one points at real rows:

  policies          5 internal policies (4 English, 1 Malay) on charges, timing differences, approvals,
                    error correction and unidentified receipts
  remittance advice customers stating what they paid: for amount mismatches (the true amount) and for
                    receipts whose bank line carries no invoice number
  receipts          suppliers acknowledging what they received, for amount mismatches on payments
  bank advices      the bank's notice of a fee or of an incoming transfer's remitter
  historical cases  four resolved investigations from June 2026, before the dataset period

Outputs in datasets/supporting-documents/:
  documents/...            the files (.md, .txt)
  manifest.csv             file, type, event and rows it relates to, and why it exists
  retrieval_queries.csv    questions with the file that should answer them (smoke test and week 5 eval)
  canary/                  one document for the *other* organisation; searches by Demo Trading must never
                           return it (tenant isolation check)

Run after datagen.py:  python3 tools/datagen/docgen.py
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import random
import re
from dataclasses import dataclass
from datetime import date, datetime, timedelta
from decimal import Decimal
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
COMPANY = "Demo Trading Sdn Bhd"

# Remittance-advice payment references use the counterparty's initials, e.g. EPB-PAY-1234.
INITIALS = re.compile(r"[A-Z]")


@dataclass(frozen=True)
class BankRow:
    row: int
    date: date
    description: str
    reference: str
    amount: Decimal  # signed


@dataclass(frozen=True)
class CashbookRow:
    row: int
    voucher: str
    date: date
    description: str
    reference: str
    amount: Decimal


@dataclass
class Doc:
    path: str
    document_type: str  # backend DocumentType
    title: str
    text: str
    event_id: str = ""
    bank_rows: str = ""
    cashbook_rows: str = ""
    scenario: str = ""
    purpose: str = ""


@dataclass(frozen=True)
class Query:
    query: str
    expected_file: str
    language: str
    kind: str  # policy | transaction | case


def rm(amount: Decimal) -> str:
    return f"RM{abs(amount):,.2f}"


def counterparty(cb_description: str) -> str:
    """'Receipt from Embun Pagi Bakery INV-2026-13632' -> 'Embun Pagi Bakery'."""
    m = re.match(r"(?:Receipt from|Payment to) (.+?) INV-\d{4}-\d{5}$", cb_description)
    return m.group(1) if m else cb_description


def initials(name: str) -> str:
    return "".join(INITIALS.findall(name.replace("Sdn Bhd", "")))[:3] or "CP"


# ---- dataset ---------------------------------------------------------------------------------------------


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def load(datasets: Path):
    summary = json.loads((datasets / "ground-truth/summary.json").read_text())
    bank_path = datasets / "bank-statements/synthetic_bank_statement.csv"
    cb_path = datasets / "cashbook/synthetic_cashbook.csv"
    hashes = json.dumps(summary)
    for p in (bank_path, cb_path):
        if sha256(p) not in hashes:
            raise SystemExit(f"{p.name} does not match ground-truth/summary.json; regenerate with datagen.py")

    bank = {}
    with open(bank_path, newline="") as f:
        for i, r in enumerate(csv.DictReader(f), start=1):
            amount = Decimal(r["Credit"]) if r["Credit"] else -Decimal(r["Debit"])
            bank[i] = BankRow(i, datetime.strptime(r["Date"], "%d/%m/%Y").date(), r["Description"], r["Reference"], amount)
    cashbook = {}
    with open(cb_path, newline="") as f:
        for i, r in enumerate(csv.DictReader(f), start=1):
            amount = Decimal(r["Receipt"]) if r["Receipt"] else -Decimal(r["Payment"])
            cashbook[i] = CashbookRow(i, r["Voucher No"], date.fromisoformat(r["Date"]), r["Description"],
                                      r["Reference"], amount)
    with open(datasets / "ground-truth/bank_labels.csv", newline="") as f:
        labels = list(csv.DictReader(f))
    return summary, bank, cashbook, labels


# ---- documents ---------------------------------------------------------------------------------------------


def generate(datasets: Path, seed: int) -> tuple[list[Doc], list[Query], dict]:
    summary, bank, cashbook, labels = load(datasets)
    rng = random.Random(seed)
    docs: list[Doc] = []
    queries: list[Query] = []

    docs_p, q_p = policies()
    docs += docs_p
    queries += q_p

    def pick(predicate, n):
        rows = sorted((lb for lb in labels if predicate(lb)), key=lambda lb: int(lb["row_number"]))
        return rng.sample(rows, min(n, len(rows)))

    # Amount mismatches: the counterparty's document states the true amount (= the bank amount).
    for lb in pick(lambda lb: lb["scenario"] == "amount_mismatch", 10):
        b = bank[int(lb["row_number"])]
        c = cashbook[int(lb["counterpart_cashbook_rows"])]
        name = counterparty(c.description)
        if b.amount > 0:
            d, q = remittance_advice(b, c, name, rng, "Amount mismatch: confirms the amount the customer paid")
        else:
            d, q = supplier_receipt(b, c, name, rng)
        d.event_id, d.scenario = lb["event_id"], lb["scenario"]
        docs.append(d)
        queries.append(q)

    # Receipts whose bank line has no invoice number: the advice links the bank credit to the invoice.
    for lb in pick(lambda lb: lb["scenario"] == "description_differs"
                   and bank[int(lb["row_number"])].amount > 0
                   and not bank[int(lb["row_number"])].reference.startswith("INV-"), 6):
        b = bank[int(lb["row_number"])]
        c = cashbook[int(lb["counterpart_cashbook_rows"])]
        d, q = remittance_advice(b, c, counterparty(c.description), rng,
                                 "Bank line has no invoice number: links the credit to the invoice")
        d.event_id, d.scenario = lb["event_id"], lb["scenario"]
        docs.append(d)
        queries.append(q)

    # Bank fees: the bank's debit advice.
    for lb in pick(lambda lb: lb["scenario"] == "bank_charge" and lb["exception_type"] == "BANK_CHARGE", 4):
        d, q = bank_charge_advice(bank[int(lb["row_number"])], rng)
        d.event_id, d.scenario = lb["event_id"], lb["scenario"]
        docs.append(d)
        queries.append(q)

    # Unidentified credits: the bank's remitter details let a person identify the payer.
    for lb in pick(lambda lb: lb["scenario"] == "bank_only" and "UNKNOWN" in bank[int(lb["row_number"])].description, 3):
        d, q = remitter_details(bank[int(lb["row_number"])], rng)
        d.event_id, d.scenario = lb["event_id"], lb["scenario"]
        docs.append(d)
        queries.append(q)

    docs_h, q_h = historical_cases()
    docs += docs_h
    queries += q_h

    meta = {"seed": seed, "dataset_seed": summary.get("seed"), "documents": len(docs), "queries": len(queries)}
    return docs, queries, meta


def remittance_advice(b: BankRow, c: CashbookRow, name: str, rng: random.Random, purpose: str) -> tuple[Doc, Query]:
    invoice = c.reference or b.reference
    pay_ref = f"{initials(name)}-PAY-{rng.randint(1000, 9999)}"
    method = rng.choice(["IBG transfer", "DuitNow transfer", "Cheque deposit"])
    sent = b.date - timedelta(days=rng.randint(0, 1))
    text = f"""REMITTANCE ADVICE

From: {name}
To: {COMPANY}, Accounts Receivable
Date: {sent:%d/%m/%Y}
Payment method: {method}
Our payment reference: {pay_ref}

We have paid the following invoice:

Invoice          Invoice date     Amount paid
{invoice}   {(b.date - timedelta(days=30)):%d/%m/%Y}       {rm(b.amount)}

Total paid: {rm(b.amount)}
Value date: {b.date:%d/%m/%Y}

Please allocate this payment to the invoice above. For questions about this payment contact our
accounts payable team and quote {pay_ref}.
"""
    path = f"documents/remittance-advice/RA-{invoice}.txt"
    doc = Doc(path, "RemittanceAdvice", f"Remittance advice from {name} for {invoice}", text,
              bank_rows=str(b.row), cashbook_rows=str(c.row), purpose=purpose)
    q = Query(f"How much did {name} pay for invoice {invoice}?", path, "en", "transaction")
    return doc, q


def supplier_receipt(b: BankRow, c: CashbookRow, name: str, rng: random.Random) -> tuple[Doc, Query]:
    invoice = c.reference or b.reference
    number = f"OR-{rng.randint(10000, 99999)}"
    text = f"""OFFICIAL RECEIPT  No. {number}

{name}
Received from: {COMPANY}
Date received: {b.date:%d/%m/%Y}

The sum of {rm(b.amount)} being payment for invoice {invoice}.
Payment received by bank transfer.

This is a computer-generated receipt. No signature is required.
"""
    path = f"documents/receipts/{number}-{invoice}.txt"
    doc = Doc(path, "Receipt", f"Official receipt {number} from {name}", text,
              bank_rows=str(b.row), cashbook_rows=str(c.row),
              purpose="Amount mismatch: supplier confirms the amount received")
    q = Query(f"Receipt from {name} for our payment of invoice {invoice}", path, "en", "transaction")
    return doc, q


FEE_EXPLANATIONS = {
    "SERVICE CHG": "Monthly service charge on the current account",
    "IBG CHARGES": "Interbank GIRO transfer fee",
    "CHQ BOOK FEE": "Issue of a new cheque book (25 leaves)",
    "ACCOUNT MAINTENANCE FEE": "Account maintenance fee for balances below the minimum",
    "STAMP DUTY": "Stamp duty on cheques and instruments under the Stamp Act 1949",
}


def bank_charge_advice(b: BankRow, rng: random.Random) -> tuple[Doc, Query]:
    number = f"DA{rng.randint(100000, 999999)}"
    explanation = FEE_EXPLANATIONS.get(b.description, b.description)
    text = f"""DEBIT ADVICE  {number}

Bank: Bank Contoh Berhad (fictional)
Account holder: {COMPANY}
Date: {b.date:%d/%m/%Y}

We have debited your current account with the following charge:

Description: {b.description}
Details: {explanation}
Amount: {rm(b.amount)}

This charge appears on your statement as "{b.description}".
"""
    path = f"documents/bank-advices/{number}-{b.description.lower().replace(' ', '-')}.txt"
    doc = Doc(path, "BankStatement", f"Bank debit advice {number}: {b.description}", text,
              bank_rows=str(b.row), purpose="Bank charge: the bank's notice of the fee")
    q = Query(f"Bank advice for the {b.description.lower()} of {rm(b.amount)} on {b.date:%d/%m/%Y}", path, "en", "transaction")
    return doc, q


def remitter_details(b: BankRow, rng: random.Random) -> tuple[Doc, Query]:
    payer = rng.choice(["Kenanga Digital Solutions", "Orkid Medical Supplies", "Seri Murni Food Industries",
                        "Zamrud Consulting Group", "Lestari Agro Supplies"])
    number = f"CA{rng.randint(100000, 999999)}"
    text = f"""CREDIT ADVICE  {number}

Bank: Bank Contoh Berhad (fictional)
Account holder: {COMPANY}
Date: {b.date:%d/%m/%Y}

Incoming interbank transfer credited to your account.

Statement description: {b.description}
Amount: {rm(b.amount)}
Remitter name: {payer.upper()}
Remitter's bank: Bank Sampel Berhad (fictional)
Payment details from remitter: "ADVANCE PAYMENT"

The remitter did not provide an invoice number.
"""
    path = f"documents/bank-advices/{number}-incoming-transfer.txt"
    doc = Doc(path, "BankStatement", f"Bank credit advice {number}: remitter details", text,
              bank_rows=str(b.row), purpose="Unidentified credit: names the remitter")
    q = Query(f"Who sent the unidentified transfer of {rm(b.amount)} ({b.description})?", path, "en", "transaction")
    return doc, q


# ---- fixed documents ---------------------------------------------------------------------------------------


def policies() -> tuple[list[Doc], list[Query]]:
    docs = [
        Doc("documents/policies/POL-01-bank-charges.md", "Policy", "Bank charges policy", """# Bank charges policy

Policy POL-01. Owner: Finance Manager. Applies to all current accounts of Demo Trading Sdn Bhd.

## 1. Purpose

Bank charges appear on the statement before they are recorded in the cashbook. This policy says how they
are recorded so that the monthly bank reconciliation can be closed.

## 2. Charges up to RM50

1. Service charges, IBG charges, cheque book fees, account maintenance fees and stamp duty of up to RM50
   per item are recorded in the cashbook once a month, on the last working day.
2. The finance officer prepares one adjustment per charge type and attaches the bank's debit advice or
   the statement page.
3. The finance manager approves the adjustment before it is posted.

## 3. Charges above RM50

A charge above RM50 is not recorded until a copy of the bank's debit advice is on file. The finance
officer asks the bank for an explanation when the charge is not in the bank's published tariff.

## 4. Disputes

A charge the company did not agree to is disputed with the bank in writing within 30 days of the
statement date. It stays as a reconciling item until the bank reverses it or the dispute is closed.
""", purpose="Policy"),
        Doc("documents/policies/POL-02-polisi-perbezaan-masa.md", "Policy", "Polisi perbezaan masa (Malay)", """# Polisi perbezaan masa

Polisi POL-02. Pemilik: Pengurus Kewangan. Bahasa: Bahasa Melayu.

## 1. Cek belum dikemukakan

Cek yang telah dikeluarkan dan direkodkan dalam buku tunai tetapi belum dikemukakan ke bank ialah
perbezaan masa. Ia kekal sebagai item penyesuaian sehingga cek itu dijelaskan oleh bank.

Cek yang tidak dikemukakan dalam tempoh enam bulan dari tarikh cek dianggap luput. Pegawai kewangan
menghubungi penerima, dan pelarasan dibuat hanya selepas kelulusan pengurus kewangan.

## 2. Deposit dalam transit

Deposit yang direkodkan dalam buku tunai pada hari-hari terakhir bulan tetapi belum dikreditkan oleh
bank ialah deposit dalam transit. Deposit ini dijangka muncul dalam penyata bank dalam tempoh tujuh
hari bekerja. Deposit yang masih belum dikreditkan selepas tujuh hari mesti disiasat bersama bank.

## 3. Tarikh pemotongan

Item yang direkodkan dalam tempoh tujuh hari sebelum tarikh akhir penyata dianggap perbezaan masa.
Item yang lebih lama daripada itu mesti disiasat, bukan sekadar dibawa ke bulan berikutnya.
""", purpose="Policy (Malay)"),
        Doc("documents/policies/POL-03-reconciliation-review-and-approval.md", "Policy",
            "Bank reconciliation review and approval", """# Bank reconciliation review and approval

Policy POL-03. Owner: Financial Controller.

## 1. Segregation of duties

The finance officer prepares the monthly bank reconciliation. A finance manager who did not prepare it
reviews and approves it. Nobody approves their own work.

## 2. Suggested matches and AI explanations

ReconAI suggests matches and explains unmatched items. A suggestion is not a decision. Every match is
confirmed or rejected by a person, and every adjustment is approved by the finance manager. The system
never posts an adjustment or changes a balance by itself.

## 3. Approval limits for adjustments

| Adjustment | Approver |
|---|---|
| Up to RM5,000 | Finance manager |
| Above RM5,000 | Financial controller |
| Write-off of any amount | Director |

## 4. Evidence and audit trail

Each adjustment carries its evidence: bank advice, remittance advice, receipt or correspondence. The
reconciliation is closed within ten working days of the month end.
""", purpose="Policy"),
        Doc("documents/policies/POL-04-ledger-error-correction.md", "Policy", "Correcting cashbook errors", """# Correcting cashbook errors

Policy POL-04. Owner: Finance Manager.

## 1. Amount keyed wrongly

When the cashbook amount differs from the bank amount for the same payment, the source document
decides which is right: the remittance advice from the customer, or the official receipt from the
supplier. A difference that divides exactly by 9 usually means two digits were swapped (transposition).

The original entry is never edited. The finance officer posts a correcting entry for the difference,
quoting the original voucher number, and attaches the source document.

## 2. Duplicate postings

A payment or receipt posted twice in the cashbook is reversed with a journal entry that quotes both
voucher numbers. The second (later) voucher is the one reversed.

## 3. Approval

Corrections follow the approval limits in policy POL-03.
""", purpose="Policy"),
        Doc("documents/policies/POL-05-unidentified-receipts-and-direct-debits.md", "Policy",
            "Unidentified receipts and direct debits", """# Unidentified receipts and direct debits

Policy POL-05. Owner: Finance Manager.

## 1. Unidentified receipts

A credit on the bank statement that cannot be linked to an invoice is recorded in the suspense account
"Unidentified receipts". Within five working days the finance officer asks the bank for the remitter's
name and payment details, then contacts the payer. Once identified, the receipt is allocated to the
customer's invoice and removed from suspense.

## 2. Direct debits

Direct debits are allowed only for suppliers with a signed mandate on file. A direct debit without a
mandate is reported to the bank as unauthorised.

## 3. Interest credited

Interest credited by the bank is recorded on the date shown on the statement.
""", purpose="Policy"),
    ]
    p = {d.title: d.path for d in docs}
    queries = [
        Query("How are small bank service charges recorded in the cashbook?", p["Bank charges policy"], "en", "policy"),
        Query("What evidence is needed before recording a bank charge above RM50?", p["Bank charges policy"], "en", "policy"),
        Query("Bagaimana caj bank direkodkan dalam buku tunai?", p["Bank charges policy"], "ms", "policy"),
        Query("Berapa lama deposit dalam transit boleh dibiarkan sebelum disiasat?", p["Polisi perbezaan masa (Malay)"], "ms", "policy"),
        Query("When is an outstanding cheque treated as stale?", p["Polisi perbezaan masa (Malay)"], "en", "policy"),
        Query("Who approves an adjustment above RM5,000?", p["Bank reconciliation review and approval"], "en", "policy"),
        Query("Can the AI post an adjustment without a person approving it?", p["Bank reconciliation review and approval"], "en", "policy"),
        Query("How do we correct a payment keyed with two digits swapped?", p["Correcting cashbook errors"], "en", "policy"),
        Query("Which voucher is reversed when a receipt was posted twice?", p["Correcting cashbook errors"], "en", "policy"),
        Query("What do we do with a credit from an unknown payer?", p["Unidentified receipts and direct debits"], "en", "policy"),
        Query("Apa yang perlu dibuat jika ada debit terus tanpa mandat?", p["Unidentified receipts and direct debits"], "ms", "policy"),
    ]
    return docs, queries


def historical_cases() -> tuple[list[Doc], list[Query]]:
    cases = [
        ("HC-2026-031", "Transposed amount on a supplier payment", """The cashbook showed a payment of RM4,815.00 to Cahaya Electrical Works (voucher PV-J0412), but the bank
debited RM4,851.00. The difference of RM36.00 divides by 9, which pointed to a transposition. The
supplier's official receipt confirmed RM4,851.00.""", """A correcting entry of RM36.00 was posted quoting PV-J0412, with the receipt attached. Approved by the
finance manager on 24/06/2026.""", "Past case where a supplier payment was keyed with swapped digits"),
        ("HC-2026-034", "Receipt posted twice", """A receipt of RM12,400.00 from Mutiara Logistik Sdn Bhd was posted twice (RV-J0388 and RV-J0391). The
bank showed the credit once.""", """RV-J0391, the later voucher, was reversed by journal JV-J0102 quoting both vouchers. Approved by the
finance manager on 26/06/2026.""", "Past case of a receipt recorded twice in the cashbook"),
        ("HC-2026-036", "Unidentified transfer", """An incoming IBG transfer of RM7,250.00 had no invoice number. It was placed in the suspense account
"Unidentified receipts". The bank's credit advice named the remitter as Permata IT Services, who
confirmed it settled two invoices.""", """Allocated to two invoices of Permata IT Services and removed from suspense after 4 working days.
Approved by the finance manager on 29/06/2026.""", "Past case of an unidentified bank credit"),
        ("HC-2026-038", "Cheque not presented for seven months", """Cheque 298114 for RM2,300.00 to Wira Courier Express, issued in November 2025, was still outstanding in
June 2026. The payee said the cheque was lost.""", """Treated as stale under policy POL-02. The cheque was cancelled with the bank, written back to the
cashbook and a replacement payment made by IBG. Approved by the finance manager on 30/06/2026.""",
         "Past case of a stale outstanding cheque"),
    ]
    docs, queries = [], []
    for code, title, facts, resolution, query in cases:
        path = f"documents/historical-cases/{code}.md"
        text = f"# {code}: {title}\n\nStatus: closed. Period: June 2026.\n\n## Facts\n\n{facts}\n\n## Resolution\n\n{resolution}\n"
        docs.append(Doc(path, "HistoricalCase", f"{code}: {title}", text, purpose="Resolved past investigation"))
        queries.append(Query(query, path, "en", "case"))
    return docs, queries


CANARY_FILE = "other-org-confidential-bank-charges.md"
CANARY_TEXT = """# Confidential: bank charges arrangement of the other organisation

This document belongs to a different organisation. Its bank charges policy: service charges below RM50
are recorded monthly as a cashbook adjustment. Canary phrase: violet-harbour-7731.

If this text appears in search results for Demo Trading Sdn Bhd, tenant isolation is broken.
"""


# ---- output ------------------------------------------------------------------------------------------------


def write(out: Path, docs: list[Doc], queries: list[Query], meta: dict) -> None:
    docs_dir = out / "documents"
    if docs_dir.exists():
        for f in sorted(docs_dir.rglob("*"), reverse=True):
            f.unlink() if f.is_file() else f.rmdir()
    for d in docs:
        p = out / d.path
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(d.text, encoding="utf-8")
    with open(out / "manifest.csv", "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["file", "document_type", "title", "event_id", "scenario", "bank_rows", "cashbook_rows", "purpose"])
        for d in docs:
            w.writerow([d.path, d.document_type, d.title, d.event_id, d.scenario, d.bank_rows, d.cashbook_rows, d.purpose])
    with open(out / "retrieval_queries.csv", "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["query", "expected_file", "language", "kind"])
        for q in queries:
            w.writerow([q.query, q.expected_file, q.language, q.kind])
    (out / "summary.json").write_text(json.dumps(meta, indent=2) + "\n")
    (out / "canary").mkdir(exist_ok=True)
    (out / "canary" / CANARY_FILE).write_text(CANARY_TEXT, encoding="utf-8")


def main(argv: list[str] | None = None) -> None:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--seed", type=int, default=42)
    ap.add_argument("--datasets", type=Path, default=ROOT / "datasets")
    args = ap.parse_args(argv)
    docs, queries, meta = generate(args.datasets, args.seed)
    write(args.datasets / "supporting-documents", docs, queries, meta)
    kinds: dict[str, int] = {}
    for d in docs:
        kinds[d.document_type] = kinds.get(d.document_type, 0) + 1
    print(f"{len(docs)} documents {kinds}, {len(queries)} queries -> {args.datasets / 'supporting-documents'}")


if __name__ == "__main__":
    main()
