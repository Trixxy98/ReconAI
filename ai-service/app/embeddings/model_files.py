"""Download and verify local model files (bge-m3 embeddings, bge-reranker-v2-m3).

Every file is pinned to a repository revision and a hash, so the service always runs exactly the model
that was evaluated, and a tampered or truncated download is refused. Only ONNX graphs and tokenizers are
used: PyTorch checkpoints are pickles, which can run code when loaded.
"""

from __future__ import annotations

import hashlib
import logging
import os
import urllib.request
from dataclasses import dataclass
from pathlib import Path

log = logging.getLogger(__name__)


@dataclass(frozen=True)
class ModelFile:
    path: str  # local path inside the model directory
    size: int
    sha256: str | None = None  # LFS files
    git_sha1: str | None = None  # small files stored directly in git
    repo: str = ""  # source; defaults to the spec's repo
    revision: str = ""
    remote_path: str = ""  # defaults to path


@dataclass(frozen=True)
class ModelSpec:
    name: str
    repo: str
    revision: str
    files: tuple[ModelFile, ...]
    version: str = ""  # directory name; defaults to the revision

    @property
    def model_id(self) -> str:
        return f"{self.repo}@{self.revision[:7]}"


BGE_M3 = ModelSpec(
    name="bge-m3",
    repo="BAAI/bge-m3",  # MIT licence
    revision="5617a9f61b028005a4858fdac845db406aefb181",
    files=(
        ModelFile("onnx/model.onnx", 724_923,
                  sha256="f84251230831afb359ab26d9fd37d5936d4d9bb5d1d5410e66442f630f24435b"),
        ModelFile("onnx/model.onnx_data", 2_266_820_608,
                  sha256="1eebfb28493f67bba03ce0ef64bfdc7fc5a3bd9d7493f818bb1d78cd798416b4"),
        ModelFile("onnx/Constant_7_attr__value", 65_552, git_sha1="3cdc05e5f550d8bd136f28efcea0ad5e6b4169c8"),
        ModelFile("onnx/tokenizer.json", 17_082_821,
                  sha256="6710678b12670bc442b99edc952c4d996ae309a7020c1fa0096dd245c2faf790"),
    ),
)
MODEL_ID = BGE_M3.model_id

# Reranker: BAAI publishes only safetensors (needs torch). The ONNX graph is the onnx-community export of the
# same model; scripts/reranker_parity.py checked it against the official BAAI weights. The tokenizer comes
# from the official BAAI repository.
_RERANKER_ONNX_REPO = "onnx-community/bge-reranker-v2-m3-ONNX"
_RERANKER_ONNX_REV = "6f5ff65298512715a1e669753bc754d2bc8f367b"
_RERANKER_BAAI_REV = "953dc6f6f85a1b2dbfca4c34a2796e7dde08d41e"
_RERANKER_TOKENIZER = ModelFile("tokenizer.json", 17_098_273,
                                sha256="69564b696052886ed0ac63fa393e928384e0f8caada38c1f4864a9bfbf379c15",
                                repo="BAAI/bge-reranker-v2-m3", revision=_RERANKER_BAAI_REV)


def _onnx(path: str, size: int, sha256: str) -> ModelFile:
    return ModelFile(path, size, sha256=sha256, repo=_RERANKER_ONNX_REPO, revision=_RERANKER_ONNX_REV)


RERANKER_FP32 = ModelSpec(
    name="bge-reranker-v2-m3",
    repo="BAAI/bge-reranker-v2-m3",  # Apache-2.0
    revision=_RERANKER_BAAI_REV,
    version=f"{_RERANKER_BAAI_REV[:7]}-onnx-{_RERANKER_ONNX_REV[:7]}",
    files=(
        _onnx("onnx/model.onnx", 656_891, "faae32b124a9d54afb7e89b5e9896e03c18a9552d56d1d6b273a709a83012486"),
        _onnx("onnx/model.onnx_data", 2_271_088_656, "f009aa6c6cf21986fd7e0021fa66b20ccce27abc6900a57c7109c8496811bcbe"),
        _RERANKER_TOKENIZER,
    ),
)
RERANKER_INT8 = ModelSpec(
    name=RERANKER_FP32.name,
    repo=RERANKER_FP32.repo,
    revision=RERANKER_FP32.revision,
    version=RERANKER_FP32.version,
    files=(
        _onnx("onnx/model_int8.onnx", 570_727_094, "912fc1215c2dbff6499700534bd8d31253af01573861abbfc43afd1fab6cce5d"),
        _RERANKER_TOKENIZER,
    ),
)

_VERIFIED_MARKER = ".verified"


class ModelFileError(RuntimeError):
    pass


def model_dir(root: str | Path, spec: ModelSpec = BGE_M3) -> Path:
    return Path(root) / spec.name / (spec.version or spec.revision)


def ensure_model_files(root: str | Path, allow_download: bool, spec: ModelSpec = BGE_M3) -> Path:
    """Return the directory holding the spec's verified files, downloading missing ones if allowed.
    For bge-m3 this is the onnx/ folder (backwards compatible); otherwise the model directory."""
    target = model_dir(root, spec)
    marker = target / f"{_VERIFIED_MARKER}-{_files_key(spec)}"
    result = target / "onnx" if spec.name == BGE_M3.name else target
    if marker.exists() and all((target / f.path).is_file() for f in spec.files):
        return result
    legacy = target / _VERIFIED_MARKER  # marker written before several specs shared a directory
    if spec is BGE_M3 and legacy.exists() and all((target / f.path).is_file() for f in spec.files):
        return result

    for f in spec.files:
        dest = target / f.path
        if dest.is_file() and dest.stat().st_size == f.size and _matches(dest, f):
            continue
        if not allow_download:
            raise ModelFileError(f"Model file {f.path} is missing and downloading is disabled.")
        _download(f, dest, spec)

    marker.write_text(spec.model_id)
    return result


def _files_key(spec: ModelSpec) -> str:
    return hashlib.sha256("|".join(f.path for f in spec.files).encode()).hexdigest()[:8]


def _download(f: ModelFile, dest: Path, spec: ModelSpec) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    url = f"https://huggingface.co/{f.repo or spec.repo}/resolve/{f.revision or spec.revision}/{f.remote_path or f.path}"
    part = dest.with_name(dest.name + ".part")
    log.info("Downloading %s (%.1f MB)", f.path, f.size / 1e6)
    request = urllib.request.Request(url, headers={"User-Agent": "reconai-ai-service"})
    with urllib.request.urlopen(request, timeout=60) as response, open(part, "wb") as out:
        while chunk := response.read(8 * 1024 * 1024):
            out.write(chunk)
    if part.stat().st_size != f.size or not _matches(part, f):
        part.unlink(missing_ok=True)
        raise ModelFileError(f"Downloaded {f.path} does not match the pinned hash; refusing to use it.")
    os.replace(part, dest)


def _matches(path: Path, f: ModelFile) -> bool:
    if f.sha256:
        h = hashlib.sha256()
    else:
        # Git object id of a small file stored in git; integrity check, the size is checked too.
        h = hashlib.sha1()
        h.update(f"blob {f.size}\0".encode())
    with open(path, "rb") as fh:
        while block := fh.read(8 * 1024 * 1024):
            h.update(block)
    return h.hexdigest() == (f.sha256 or f.git_sha1)
