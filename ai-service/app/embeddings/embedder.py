"""Dense embeddings with bge-m3 (1024 dimensions, multilingual incl. Malay), run locally on CPU.

Document text never leaves the system. The model loads in the background at startup, so the service is
healthy immediately and embedding requests return 503 until the model is ready.
"""

from __future__ import annotations

import logging
import os
import threading
from typing import Literal, Protocol

import numpy as np

from app.embeddings.model_files import MODEL_ID, ensure_model_files

log = logging.getLogger(__name__)

DIMENSIONS = 1024


class Embedder(Protocol):
    model_id: str
    dimensions: int
    max_tokens: int

    def embed(self, texts: list[str]) -> tuple[np.ndarray, list[int]]:
        """Unit-length vectors (one row per text) and the indexes of texts cut at ``max_tokens``."""
        ...


class OnnxBgeM3Embedder:
    model_id = MODEL_ID
    dimensions = DIMENSIONS

    def __init__(self, onnx_dir: str, max_tokens: int = 1024, batch_size: int = 16, threads: int = 0):
        import onnxruntime as ort
        from tokenizers import Tokenizer

        self.max_tokens = max_tokens
        self.batch_size = batch_size
        self._tokenizer = Tokenizer.from_file(os.path.join(onnx_dir, "tokenizer.json"))
        self._tokenizer.no_padding()
        self._tokenizer.no_truncation()
        self._pad_id = self._tokenizer.token_to_id("<pad>")

        options = ort.SessionOptions()
        if threads > 0:
            options.intra_op_num_threads = threads
        self._session = ort.InferenceSession(
            os.path.join(onnx_dir, "model.onnx"), options, providers=["CPUExecutionProvider"]
        )
        probe, _ = self.embed(["probe"])
        if probe.shape != (1, DIMENSIONS):
            raise RuntimeError(f"Expected {DIMENSIONS} dimensions, model returned {probe.shape[1]}.")

    def embed(self, texts: list[str]) -> tuple[np.ndarray, list[int]]:
        encodings = self._tokenizer.encode_batch(texts)
        truncated = [i for i, e in enumerate(encodings) if len(e.ids) > self.max_tokens]
        ids = [self._cut(e.ids) for e in encodings]

        out = np.zeros((len(texts), DIMENSIONS), dtype=np.float32)
        # Similar lengths per batch keep padding (wasted compute) low.
        order = sorted(range(len(texts)), key=lambda i: len(ids[i]))
        for start in range(0, len(order), self.batch_size):
            batch = order[start:start + self.batch_size]
            width = max(len(ids[i]) for i in batch)
            input_ids = np.full((len(batch), width), self._pad_id, dtype=np.int64)
            mask = np.zeros((len(batch), width), dtype=np.int64)
            for row, i in enumerate(batch):
                input_ids[row, :len(ids[i])] = ids[i]
                mask[row, :len(ids[i])] = 1
            # "sentence_embedding" is bge-m3's dense output: the [CLS] vector, L2-normalised.
            vectors = self._session.run(["sentence_embedding"], {"input_ids": input_ids, "attention_mask": mask})[0]
            out[batch] = vectors
        norms = np.linalg.norm(out, axis=1, keepdims=True)
        return out / np.maximum(norms, 1e-12), truncated

    def _cut(self, ids: list[int]) -> list[int]:
        # Keep the closing </s> token when cutting, as the model was trained with it.
        return ids if len(ids) <= self.max_tokens else ids[: self.max_tokens - 1] + [ids[-1]]


State = Literal["disabled", "loading", "ready", "failed"]


class EmbeddingRuntime:
    """Owns the embedder and its loading state."""

    def __init__(self) -> None:
        self.state: State = "disabled"
        self.error: str | None = None
        self.embedder: Embedder | None = None
        self._lock = threading.Lock()  # one inference at a time; onnxruntime already uses all cores

    def start(self, model_root: str, allow_download: bool, max_tokens: int, batch_size: int, threads: int) -> None:
        self.state = "loading"

        def load() -> None:
            try:
                onnx_dir = ensure_model_files(model_root, allow_download)
                self.embedder = OnnxBgeM3Embedder(str(onnx_dir), max_tokens, batch_size, threads)
                self.state = "ready"
                log.info("Embedding model %s ready", MODEL_ID)
            except Exception as e:  # reported through /embeddings/status
                log.exception("Embedding model failed to load")
                self.error = str(e)
                self.state = "failed"

        threading.Thread(target=load, name="embedding-loader", daemon=True).start()

    def use(self, embedder: Embedder) -> None:
        """Install a ready embedder directly (tests)."""
        self.embedder, self.state, self.error = embedder, "ready", None

    def embed(self, texts: list[str]) -> tuple[np.ndarray, list[int]]:
        if self.state != "ready" or self.embedder is None:
            raise RuntimeError(f"Embedding model is {self.state}.")
        with self._lock:
            return self.embedder.embed(texts)
