import hashlib
import os
import uuid

import numpy as np
import pytest
from fastapi.testclient import TestClient

from app.embeddings import model_files
from app.embeddings.embedder import DIMENSIONS
from app.embeddings.model_files import ModelFile, ModelFileError, ModelSpec, ensure_model_files
from app.main import create_app

KEY = "test-internal-key-0123456789abcdef"
HEADERS = {"X-Internal-Api-Key": KEY, "X-Organization-Id": str(uuid.uuid4())}


class FakeEmbedder:
    model_id = "fake"
    dimensions = DIMENSIONS
    max_tokens = 5

    def embed(self, texts):
        rng = [np.random.default_rng(abs(hash(t)) % 2**32).standard_normal(DIMENSIONS) for t in texts]
        v = np.array(rng, dtype=np.float32)
        return v / np.linalg.norm(v, axis=1, keepdims=True), [i for i, t in enumerate(texts) if len(t.split()) > 5]


@pytest.fixture
def client():
    app = create_app()
    with TestClient(app) as c:
        yield c, app


def test_embeddings_return_503_until_the_model_is_ready(client):
    c, _ = client
    assert c.get("/ai/v1/embeddings/status", headers=HEADERS).json()["state"] == "disabled"
    r = c.post("/ai/v1/embeddings", json={"texts": ["bank charges"]}, headers=HEADERS)
    assert r.status_code == 503
    assert r.headers["retry-after"] == "30"


def test_embeddings_are_unit_vectors_with_truncation_reported(client):
    c, app = client
    app.state.embeddings.use(FakeEmbedder())
    r = c.post("/ai/v1/embeddings", json={"texts": ["short", "one two three four five six seven"]}, headers=HEADERS)
    body = r.json()
    assert r.status_code == 200
    assert body["dimensions"] == 1024
    assert [len(e) for e in body["embeddings"]] == [1024, 1024]
    assert all(abs(np.linalg.norm(e) - 1) < 1e-5 for e in body["embeddings"])
    assert body["truncated"] == [1]


@pytest.mark.parametrize("texts", [[], [""], ["   "], ["x" * 8001], ["t"] * 65])
def test_embedding_input_limits(client, texts):
    c, app = client
    app.state.embeddings.use(FakeEmbedder())
    assert c.post("/ai/v1/embeddings", json={"texts": texts}, headers=HEADERS).status_code == 422


def test_embeddings_require_the_internal_key(client):
    c, _ = client
    assert c.post("/ai/v1/embeddings", json={"texts": ["x"]}).status_code == 401


# --- model files ---------------------------------------------------------------------------------------


def fake_files(monkeypatch, content: bytes):
    small = b"{}"
    git = hashlib.sha1(f"blob {len(small)}\0".encode() + small).hexdigest()
    spec = ModelSpec("fake", "test/fake", "0" * 40, (
        ModelFile("onnx/model.onnx", len(content), sha256=hashlib.sha256(content).hexdigest()),
        ModelFile("onnx/tokenizer.json", len(small), git_sha1=git),
    ))
    served = {"onnx/model.onnx": content, "onnx/tokenizer.json": small}
    calls = []

    def download(file, dest, _spec):
        calls.append(file.path)
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(served[file.path])
        if not model_files._matches(dest, file):
            dest.unlink()
            raise ModelFileError("hash mismatch")

    monkeypatch.setattr(model_files, "_download", download)
    return spec, served, calls


def test_files_are_downloaded_once_and_verified(tmp_path, monkeypatch):
    spec, _, calls = fake_files(monkeypatch, b"weights")
    d = ensure_model_files(tmp_path, allow_download=True, spec=spec)
    assert (d / "onnx/model.onnx").read_bytes() == b"weights"
    assert len(calls) == 2
    ensure_model_files(tmp_path, allow_download=False, spec=spec)  # cached: no download needed
    assert len(calls) == 2


def test_corrupted_file_is_replaced(tmp_path, monkeypatch):
    spec, _, calls = fake_files(monkeypatch, b"weights")
    d = ensure_model_files(tmp_path, allow_download=True, spec=spec)
    (d / "onnx/model.onnx").write_bytes(b"weightz")  # same size, different bytes
    for marker in d.glob(".verified*"):
        marker.unlink()
    ensure_model_files(tmp_path, allow_download=True, spec=spec)
    assert calls.count("onnx/model.onnx") == 2
    assert (d / "onnx/model.onnx").read_bytes() == b"weights"


def test_tampered_download_is_refused(tmp_path, monkeypatch):
    spec, served, _ = fake_files(monkeypatch, b"weights")
    served["onnx/model.onnx"] = b"evil!!!"
    with pytest.raises(ModelFileError):
        ensure_model_files(tmp_path, allow_download=True, spec=spec)
    assert not list(model_files.model_dir(tmp_path, spec).glob(".verified*"))


def test_missing_files_without_download_permission_fail_clearly(tmp_path, monkeypatch):
    spec, _, _ = fake_files(monkeypatch, b"weights")
    with pytest.raises(ModelFileError, match="downloading is disabled"):
        ensure_model_files(tmp_path, allow_download=False, spec=spec)


# --- the real model (needs the ~2.3 GB download; run with RECONAI_MODEL_TESTS=1) ----------------------

real = pytest.mark.skipif(os.environ.get("RECONAI_MODEL_TESTS") != "1", reason="set RECONAI_MODEL_TESTS=1")


@pytest.fixture(scope="module")
def bge():
    from app.embeddings.embedder import OnnxBgeM3Embedder

    return OnnxBgeM3Embedder(str(ensure_model_files(os.environ.get("AI_EMBEDDING_MODEL_DIR", ".models"), True)))


@real
def test_real_model_pooling_is_normalised_cls(bge):
    """The ONNX 'sentence_embedding' output must equal the normalised [CLS] token (bge-m3 dense)."""
    enc = bge._tokenizer.encode("Bank service charges for July")
    ids = np.array([enc.ids], dtype=np.int64)
    tokens, sentence = bge._session.run(None, {"input_ids": ids, "attention_mask": np.ones_like(ids)})
    cls = tokens[0, 0] / np.linalg.norm(tokens[0, 0])
    assert np.allclose(cls, sentence[0], atol=1e-5)


@real
def test_real_model_batching_and_padding_do_not_change_vectors(bge):
    texts = ["Cheque 123456 deposited", "A much longer sentence about the monthly bank reconciliation process."]
    together, _ = bge.embed(texts)
    alone = np.vstack([bge.embed([t])[0] for t in texts])
    assert np.allclose(together, alone, atol=1e-4)


@real
def test_real_model_semantics_including_malay(bge):
    v, _ = bge.embed([
        "Bank service charges are recorded monthly.",
        "Caj perkhidmatan bank direkodkan setiap bulan.",  # Malay translation
        "Caj bank bulanan untuk akaun semasa.",
        "The cafeteria menu changes every Friday.",
    ])
    sim = v @ v.T
    assert sim[0, 1] > 0.8, "a translation should be very close"
    assert sim[0, 1] > sim[0, 3] + 0.2
    assert sim[1, 2] > sim[1, 3]


@real
def test_real_model_cuts_long_input_and_reports_it(bge):
    v, truncated = bge.embed(["reconciliation " * 2000, "short"])
    assert truncated == [0]
    assert v.shape == (2, 1024)


# --- ingest: extract + chunk + embed --------------------------------------------------------------------

MD = b"# Bank charges\n\nService charges below RM50 are recorded monthly.\n\n# Approvals\n\nThe manager approves."


def ingest(c, data: bytes, name: str):
    return c.post("/ai/v1/documents/ingest", params={"file_name": name}, content=data,
                  headers={**HEADERS, "Content-Type": "application/octet-stream"})


def test_ingest_returns_chunks_with_vectors(client):
    c, app = client
    app.state.embeddings.use(FakeEmbedder())
    r = ingest(c, MD, "policy.md")
    body = r.json()
    assert r.status_code == 200
    assert body["embedding_model"] == "fake"
    assert [ch["section_title"] for ch in body["chunks"]] == ["Bank charges", "Approvals"]
    assert all(len(ch["embedding"]) == 1024 for ch in body["chunks"])
    assert [ch["truncated"] for ch in body["chunks"]] == [True, False]  # fake limit: 5 words


def test_ingest_waits_for_the_model_and_rejects_unreadable_files(client):
    c, app = client
    assert ingest(c, MD, "policy.md").status_code == 503
    app.state.embeddings.use(FakeEmbedder())
    r = ingest(c, b"%PDF-broken", "x.pdf")
    assert r.status_code == 422
    assert r.json()["detail"] == "The PDF could not be read."
