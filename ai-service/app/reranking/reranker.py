"""Cross-encoder reranking with bge-reranker-v2-m3 (multilingual), run locally on CPU.

A cross-encoder reads the question and a passage *together*, so it judges relevance better than comparing
two separately computed vectors, at a higher cost per passage. It therefore only reorders the top few
candidates of hybrid retrieval.
"""

from __future__ import annotations

import os

import numpy as np

MAX_TOKENS = 512  # question + passage; chunks are ~350 tokens


class OnnxReranker:
    def __init__(self, model_dir: str, onnx_file: str, model_id: str, batch_size: int = 8, threads: int = 0):
        import onnxruntime as ort
        from tokenizers import Tokenizer

        self.model_id = model_id
        self.batch_size = batch_size
        self._tokenizer = Tokenizer.from_file(os.path.join(model_dir, "tokenizer.json"))
        self._tokenizer.no_padding()
        # Cut the passage, never the question, when the pair is too long.
        self._tokenizer.enable_truncation(MAX_TOKENS, strategy="only_second")
        self._pad_id = self._tokenizer.token_to_id("<pad>")
        options = ort.SessionOptions()
        if threads > 0:
            options.intra_op_num_threads = threads
        self._session = ort.InferenceSession(os.path.join(model_dir, "onnx", onnx_file), options,
                                             providers=["CPUExecutionProvider"])

    def score(self, query: str, passages: list[str]) -> np.ndarray:
        """Relevance in [0, 1] per passage (sigmoid of the logit, as BAAI's normalize=True)."""
        if not passages:
            return np.zeros(0, dtype=np.float32)
        encodings = self._tokenizer.encode_batch([(query, p) for p in passages])
        ids = [e.ids for e in encodings]
        logits = np.zeros(len(passages), dtype=np.float32)
        order = sorted(range(len(ids)), key=lambda i: len(ids[i]))
        for start in range(0, len(order), self.batch_size):
            batch = order[start:start + self.batch_size]
            width = max(len(ids[i]) for i in batch)
            input_ids = np.full((len(batch), width), self._pad_id, dtype=np.int64)
            mask = np.zeros((len(batch), width), dtype=np.int64)
            for row, i in enumerate(batch):
                input_ids[row, :len(ids[i])] = ids[i]
                mask[row, :len(ids[i])] = 1
            out = self._session.run(["logits"], {"input_ids": input_ids, "attention_mask": mask})[0]
            logits[batch] = out[:, 0]
        return 1 / (1 + np.exp(-logits))
