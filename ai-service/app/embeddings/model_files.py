"""Download and verify the bge-m3 ONNX files.

The revision and every file hash are pinned, so the service always runs exactly the model that was
evaluated, and a tampered or truncated download is refused. Only ONNX files are used: the PyTorch
checkpoint is a pickle, which can run code when loaded.
"""

from __future__ import annotations

import hashlib
import logging
import os
import urllib.request
from dataclasses import dataclass
from pathlib import Path

log = logging.getLogger(__name__)

REPO = "BAAI/bge-m3"  # MIT licence
REVISION = "5617a9f61b028005a4858fdac845db406aefb181"
MODEL_ID = f"{REPO}@{REVISION[:7]}"


@dataclass(frozen=True)
class ModelFile:
    path: str
    size: int
    sha256: str | None = None  # LFS files
    git_sha1: str | None = None  # small files stored directly in git


FILES = [
    ModelFile("onnx/model.onnx", 724_923,
              sha256="f84251230831afb359ab26d9fd37d5936d4d9bb5d1d5410e66442f630f24435b"),
    ModelFile("onnx/model.onnx_data", 2_266_820_608,
              sha256="1eebfb28493f67bba03ce0ef64bfdc7fc5a3bd9d7493f818bb1d78cd798416b4"),
    ModelFile("onnx/Constant_7_attr__value", 65_552, git_sha1="3cdc05e5f550d8bd136f28efcea0ad5e6b4169c8"),
    ModelFile("onnx/tokenizer.json", 17_082_821,
              sha256="6710678b12670bc442b99edc952c4d996ae309a7020c1fa0096dd245c2faf790"),
]

_VERIFIED_MARKER = ".verified"


class ModelFileError(RuntimeError):
    pass


def model_dir(root: str | Path) -> Path:
    return Path(root) / "bge-m3" / REVISION


def ensure_model_files(root: str | Path, allow_download: bool) -> Path:
    """Return the directory holding verified model files, downloading missing ones if allowed."""
    target = model_dir(root)
    marker = target / _VERIFIED_MARKER
    if marker.exists() and all((target / f.path).is_file() for f in FILES):
        return target / "onnx"

    for f in FILES:
        dest = target / f.path
        if dest.is_file() and dest.stat().st_size == f.size and _matches(dest, f):
            continue
        if not allow_download:
            raise ModelFileError(f"Model file {f.path} is missing and downloading is disabled.")
        _download(f, dest)

    marker.write_text(MODEL_ID)
    return target / "onnx"


def _download(f: ModelFile, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    url = f"https://huggingface.co/{REPO}/resolve/{REVISION}/{f.path}"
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
