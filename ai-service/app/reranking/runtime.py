"""Loads the reranker in the background, like the embedding model, and serialises inference."""

from __future__ import annotations

import logging
import threading
from collections.abc import Sequence
from typing import Literal, Protocol

from app.embeddings.model_files import RERANKER_FP32, RERANKER_INT8, ensure_model_files

log = logging.getLogger(__name__)

Variant = Literal["int8", "fp32"]
State = Literal["disabled", "loading", "ready", "failed"]


class Scorer(Protocol):
    model_id: str

    def score(self, query: str, passages: list[str]) -> Sequence[float]: ...


class RerankerRuntime:
    def __init__(self) -> None:
        self.state: State = "disabled"
        self.error: str | None = None
        self.reranker: Scorer | None = None
        self._lock = threading.Lock()

    def start(self, model_root: str, allow_download: bool, variant: Variant, threads: int) -> None:
        self.state = "loading"

        def load() -> None:
            try:
                from app.reranking.reranker import OnnxReranker

                spec = RERANKER_INT8 if variant == "int8" else RERANKER_FP32
                model_dir = ensure_model_files(model_root, allow_download, spec)
                onnx_file = "model_int8.onnx" if variant == "int8" else "model.onnx"
                self.reranker = OnnxReranker(str(model_dir), onnx_file, f"{spec.model_id}:{variant}", threads=threads)
                self.state = "ready"
                log.info("Reranker %s ready", self.reranker.model_id)
            except Exception as e:  # reported through /embeddings/status
                log.exception("Reranker failed to load")
                self.error = str(e)
                self.state = "failed"

        threading.Thread(target=load, name="reranker-loader", daemon=True).start()

    def use(self, reranker: Scorer) -> None:
        self.reranker, self.state, self.error = reranker, "ready", None

    def score(self, query: str, passages: list[str]) -> Sequence[float]:
        if self.state != "ready" or self.reranker is None:
            raise RuntimeError(f"Reranker is {self.state}.")
        with self._lock:
            return self.reranker.score(query, passages)
