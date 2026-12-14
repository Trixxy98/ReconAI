"""Upload synthetic supporting documents through the ReconAI API (so validation, audit and processing
run exactly as for a real user) and wait until they are processed.

  python3 tools/datagen/load_documents.py                         # manifest -> Demo Trading (admin)
  python3 tools/datagen/load_documents.py --email admin@other.test \\
      --files datasets/supporting-documents/canary/*.md --type Policy  # canary -> other organisation

The password is read from SEED_DEFAULT_PASSWORD (as in .env); it is never a command-line argument.
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import sys
import time
import urllib.error
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "datasets" / "supporting-documents"


def call(method: str, url: str, token: str | None = None, body: bytes | None = None, content_type: str | None = None):
    req = urllib.request.Request(url, data=body, method=method)
    if token:
        req.add_header("Authorization", f"Bearer {token}")
    if content_type:
        req.add_header("Content-Type", content_type)
    try:
        with urllib.request.urlopen(req, timeout=120) as r:  # local API only
            data = r.read()
            return r.status, json.loads(data) if data else None
    except urllib.error.HTTPError as e:
        data = e.read()
        try:
            return e.code, json.loads(data)
        except ValueError:
            return e.code, {"title": data.decode(errors="replace")}


def multipart(file: Path, document_type: str) -> tuple[bytes, str]:
    boundary = uuid.uuid4().hex
    parts = [
        f'--{boundary}\r\nContent-Disposition: form-data; name="documentType"\r\n\r\n{document_type}\r\n'.encode(),
        f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{file.name}"\r\n'
        f"Content-Type: application/octet-stream\r\n\r\n".encode() + file.read_bytes() + b"\r\n",
        f"--{boundary}--\r\n".encode(),
    ]
    return b"".join(parts), f"multipart/form-data; boundary={boundary}"


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="Upload synthetic documents through the API")
    ap.add_argument("--api", default="http://localhost:5080/api/v1")
    ap.add_argument("--email", default="admin@demo.test")
    ap.add_argument("--files", nargs="*", type=Path, help="upload these instead of the manifest")
    ap.add_argument("--type", default="Other", help="document type for --files")
    ap.add_argument("--timeout", type=int, default=600, help="seconds to wait for processing")
    args = ap.parse_args(argv)

    password = os.environ.get("SEED_DEFAULT_PASSWORD")
    if not password:
        print("Set SEED_DEFAULT_PASSWORD (e.g. `set -a; . ./.env; set +a`).", file=sys.stderr)
        return 2
    status, login = call("POST", f"{args.api}/auth/login", body=json.dumps({"email": args.email, "password": password}).encode(),
                         content_type="application/json")
    if status != 200:
        print(f"Login failed ({status})", file=sys.stderr)
        return 1
    token = login["accessToken"]

    if args.files:
        items = [(f, args.type) for f in args.files]
    else:
        with open(DOCS / "manifest.csv", newline="") as f:
            items = [(DOCS / r["file"], r["document_type"]) for r in csv.DictReader(f)]

    ids, counts = [], {"uploaded": 0, "already there": 0, "rejected": 0}
    for file, doc_type in items:
        body, ctype = multipart(file, doc_type)
        status, res = call("POST", f"{args.api}/documents", token, body, ctype)
        if status == 201:
            counts["uploaded"] += 1
            ids.append(res["id"])
        elif status == 409:
            counts["already there"] += 1
            ids.append(res["existingDocumentId"])
        else:
            counts["rejected"] += 1
            print(f"  {file.name}: {status} {res.get('title') if res else ''}", file=sys.stderr)
    print(", ".join(f"{v} {k}" for k, v in counts.items()))

    deadline = time.time() + args.timeout
    wanted = set(ids)
    while True:
        _, docs = call("GET", f"{args.api}/documents", token)
        mine = [d for d in docs if d["id"] in wanted]
        waiting = [d for d in mine if d["status"] in ("Uploaded", "Processing")]
        if not waiting or time.time() > deadline:
            break
        time.sleep(2)
    ready = [d for d in mine if d["status"] == "Ready"]
    failed = [d for d in mine if d["status"] == "Failed"]
    print(f"{len(ready)} ready ({sum(d['chunkCount'] for d in ready)} passages), {len(failed)} failed, {len(waiting)} still waiting")
    for d in failed:
        print(f"  failed: {d['fileName']}: {d['processingError']}", file=sys.stderr)
    return 0 if not failed and not waiting and counts["rejected"] == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
