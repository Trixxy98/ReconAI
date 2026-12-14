"""One-off check: the ONNX reranker (onnx-community export, run by app.reranking) must score like the
official BAAI/bge-reranker-v2-m3 weights run with PyTorch.

Needs torch and transformers, which the service does not use. Run in a throwaway environment:
  uv run --with torch --with transformers --with safetensors python scripts/reranker_parity.py <official_dir>
"""

import sys
import time
from pathlib import Path

import numpy as np
import torch
from transformers import AutoModelForSequenceClassification, AutoTokenizer

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from app.embeddings.model_files import RERANKER_FP32, model_dir
from app.reranking.reranker import OnnxReranker

PAIRS = [
    ("How are small bank service charges recorded?", "Service charges of up to RM50 per item are recorded in the cashbook once a month."),
    ("How are small bank service charges recorded?", "The cafeteria menu changes every Friday."),
    ("Bagaimana caj bank direkodkan?", "Bank service charges below RM50 are recorded monthly as a cashbook adjustment."),
    ("When is an outstanding cheque treated as stale?", "Cek yang tidak dikemukakan dalam tempoh enam bulan dari tarikh cek dianggap luput."),
    ("When is an outstanding cheque treated as stale?", "Deposit yang direkodkan pada hari-hari terakhir bulan ialah deposit dalam transit."),
    ("How much did Orkid Medical Supplies pay for INV-2026-12522?", "REMITTANCE ADVICE From: Orkid Medical Supplies. Invoice INV-2026-12522 Amount paid RM5,210.40"),
    ("How much did Orkid Medical Supplies pay for INV-2026-12522?", "OFFICIAL RECEIPT Orkid Medical Supplies, invoice INV-2026-13113, RM824.20"),
    ("Who approves an adjustment above RM5,000?", "| Above RM5,000 | Financial controller |"),
    ("Past case of a receipt recorded twice", "RV-J0391, the later voucher, was reversed by journal JV-J0102 quoting both vouchers."),
    ("Past case of a receipt recorded twice", "A payment or receipt posted twice in the cashbook is reversed with a journal entry."),
    ("x", "reconciliation " * 600),  # truncation path
]


def main(official: str) -> int:
    tok = AutoTokenizer.from_pretrained(official)
    model = AutoModelForSequenceClassification.from_pretrained(official, use_safetensors=True).eval()
    with torch.no_grad():
        batch = tok([q for q, _ in PAIRS], [p for _, p in PAIRS], padding=True, truncation="only_second",
                    max_length=512, return_tensors="pt")
        reference = torch.sigmoid(model(**batch).logits[:, 0]).numpy()

    d = str(model_dir(".models", RERANKER_FP32))
    queries_by_pair = PAIRS
    ok = True
    for onnx_file, tolerance in (("model.onnx", 1e-3), ("model_int8.onnx", 0.05)):
        r = OnnxReranker(d, onnx_file, "parity")
        t = time.perf_counter()
        scores = np.array([r.score(q, [p])[0] for q, p in queries_by_pair])
        elapsed = time.perf_counter() - t
        diff = np.abs(scores - reference)
        order_same = [list(np.argsort(-reference[i:i + 2])) == list(np.argsort(-scores[i:i + 2])) for i in (0, 3, 5, 8)]
        print(f"{onnx_file:18} max |diff| {diff.max():.5f}  mean {diff.mean():.5f}  "
              f"pair orders kept {sum(order_same)}/{len(order_same)}  ({elapsed / len(PAIRS) * 1000:.0f} ms/pair)")
        ok &= diff.max() <= tolerance and all(order_same)
    print("reference scores:", np.round(reference, 4).tolist())
    print("PARITY OK" if ok else "PARITY FAILED")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
