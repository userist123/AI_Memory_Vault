"""Test helpers for the signed release gate: throwaway ed25519 keys, a trust anchor, signed tags.

Everything lives under a tmp directory the caller owns; nothing touches the real ~/.claude or a real key.
"""
from __future__ import annotations

import importlib.util
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SIG_PATH = ROOT / ".claude" / "skills" / "cost-router" / "lib" / "release_sig.py"


def load_sig(name: str = "release_sig_t"):
    spec = importlib.util.spec_from_file_location(name, SIG_PATH)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def keygen(module_name: str) -> str:
    """Absolute path of the OpenSSH key tool. Without it the signature tests cannot prove anything, so they fail
    (never skip: the release gate must not silently lose its coverage) with a message that says what to install."""
    sig = load_sig(module_name)
    ssh = sig.ssh_keygen_exe(sig.git_exe())
    if ssh is None:
        import pytest
        pytest.fail("ssh-keygen not found: these release-signature tests need the OpenSSH client (Debian/Ubuntu: "
                    "package openssh-client; Windows: Git for Windows or the OpenSSH Client feature)", pytrace=False)
    return ssh


def make_key(directory: Path, name: str = "k") -> tuple[Path, str]:
    """(private key path, 'ssh-ed25519 <b64>') of a fresh passphrase-less ed25519 key."""
    ssh = keygen("release_sig_keygen")
    directory.mkdir(parents=True, exist_ok=True)
    key = directory / name
    subprocess.run([ssh, "-q", "-t", "ed25519", "-N", "", "-C", "test", "-f", str(key)], check=True,
                   capture_output=True, stdin=subprocess.DEVNULL)
    pub = (directory / (name + ".pub")).read_text(encoding="utf-8").split()
    return key, f"{pub[0]} {pub[1]}"


def anchor_line(pub: str, principal: str = "cost-router-release", options: str = 'namespaces="git"') -> str:
    return f"{principal} {options} {pub}"


def write_anchor(home: Path, *lines: str, raw: bytes | None = None) -> Path:
    p = home / ".claude" / "trust" / "allowed_signers"
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_bytes(raw if raw is not None else ("\n".join(lines) + "\n").encode("utf-8"))
    return p


def raw_tag(object_sha: str, tag: str, message: str, *, key: Path, headers: str | None = None, ns: str = "git",
            when: int = 1_700_000_000, otype: str = "commit") -> bytes:
    """Hand-built signed tag bytes (for the hostile variants); `headers` replaces the default header block."""
    ssh = keygen("release_sig_raw")
    head = headers if headers is not None else (
        f"object {object_sha}\ntype {otype}\ntag {tag}\ntagger t <t@t> {when} +0000\n")
    payload = (head + "\n" + message).encode("utf-8")
    import tempfile
    with tempfile.TemporaryDirectory() as d:
        f = Path(d) / "p"
        f.write_bytes(payload)
        subprocess.run([ssh, "-Y", "sign", "-n", ns, "-f", str(key), str(f)], check=True, capture_output=True,
                       stdin=subprocess.DEVNULL)
        return payload + (Path(d) / "p.sig").read_bytes()


def put_tag(repo: Path, name: str, data: bytes) -> str:
    """Store `data` as a tag object and point refs/tags/<name> at it; returns the oid."""
    g = ["git", "-C", str(repo)]
    oid = subprocess.run([*g, "hash-object", "-t", "tag", "-w", "--stdin", "--literally"], input=data,
                         capture_output=True, check=True).stdout.decode().strip()
    subprocess.run([*g, "update-ref", f"refs/tags/{name}", oid], check=True, capture_output=True)
    return oid
