"""SHA-256 pinning for downloaded assets (HDRI, models). Fail closed.

A download is written to disk only after its SHA-256 matches the pin for its key. Pins come from two files:
  shipped   scripts/asset_pins.json (in the synced skill folder; may be empty)
  recorded  %USERPROFILE%\\.claude\\animatie-3d.asset_pins.json (user level, outside the synced folder)
Shipped pins win; if a shipped and a recorded pin disagree for a key the key is refused.
Unpinned key: trust on first use, attested by the source. The Poly Haven files API (HTTPS) gives size and md5 per
file; only when the downloaded bytes match BOTH is the SHA-256 recorded (atomic write). Any mismatch (truncated body,
wrong md5) = refusal, nothing written, nothing recorded. A pinned key is verified by SHA-256 only.
ANIM3D_PIN_RECORD=1 (manual mode) behaves the same and also needs the size/md5 attestation.
Pure stdlib, no bpy: importable from Blender and from tests.
"""
import hashlib
import json
import os
import re

SHIPPED_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "asset_pins.json")
# ANIM3D_PINS_FILE overrides the shipped manifest path (tests only; the owner's shell does not set it).
PINS_FILE = os.environ.get("ANIM3D_PINS_FILE") or SHIPPED_FILE
USER_PINS_FILE = os.path.join(os.path.expanduser("~"), ".claude", "animatie-3d.asset_pins.json")
_HEX = re.compile(r"^[0-9a-f]{64}$")


class PinError(Exception):
    pass


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def recorded_path_for(pins_path):
    """Recorded-pins file for a shipped manifest path. Only the real shipped file maps to the user-level file;
    any override (tests) gets a sibling file so a test never touches the owner's home."""
    if os.path.abspath(pins_path) == os.path.abspath(SHIPPED_FILE):
        return USER_PINS_FILE
    return f"{pins_path}.recorded"


def _read_pins(path, required):
    try:
        with open(path, encoding="utf-8") as f:
            pins = json.load(f)
    except FileNotFoundError:
        if required:
            raise PinError(f"manifestul de hash-uri lipsește ({path})")
        return {}
    except (OSError, ValueError) as e:
        raise PinError(f"manifestul de hash-uri lipsește sau e invalid ({path}): {e}")
    if not isinstance(pins, dict):
        raise PinError(f"manifest invalid (se aștepta un obiect JSON): {path}")
    out = {}
    for k, v in pins.items():
        v = str(v).lower()
        if not _HEX.match(v):
            raise PinError(f"pin invalid pentru {k} în {path}")
        out[k] = v
    return out


def load_pins(path=PINS_FILE, recorded=None):
    """Merged pins (hex lower-cased). Shipped and recorded disagreeing on a key -> PinError."""
    shipped = _read_pins(path, True)
    rec = _read_pins(recorded or recorded_path_for(path), False)
    for k, v in rec.items():
        if k in shipped and shipped[k] != v:
            raise PinError(f"pin în conflict pentru {k}: livrat {shipped[k]}, înregistrat {v}; refuzat")
    merged = dict(rec)
    merged.update(shipped)
    return merged


def is_pinned(key, pins_path=PINS_FILE):
    return key in load_pins(pins_path)


def record_enabled():
    return os.environ.get("ANIM3D_PIN_RECORD") == "1"


def check_attestation(data, attest):
    """attest = {"size": int, "md5": hex} from the source API. Both must match the bytes."""
    if not attest or attest.get("size") is None or not attest.get("md5"):
        raise PinError("fără atestare size/md5 de la sursă: pin nou refuzat")
    if len(data) != int(attest["size"]):
        raise PinError(f"dimensiune diferită de cea atestată de sursă ({len(data)} != {attest['size']}); fișier refuzat")
    if hashlib.md5(data).hexdigest() != str(attest["md5"]).lower():
        raise PinError("md5 diferit de cel atestat de sursă; fișier refuzat")


def _write_recorded(path, key, digest):
    cur = _read_pins(path, False)
    cur[key] = digest
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    tmp = f"{path}.tmp"
    try:
        with open(tmp, "w", encoding="utf-8", newline="\n") as f:
            json.dump(cur, f, indent=2, sort_keys=True)
            f.write("\n")
        os.replace(tmp, path)
    finally:
        if os.path.exists(tmp):
            os.remove(tmp)


def check(key, digest, pins_path=PINS_FILE, record=None, data=None, attest=None):
    """Raise PinError unless digest matches the pin for key. Unpinned: record it only if data matches attest
    (size and md5). record=False forbids recording."""
    digest = digest.lower()
    pins = load_pins(pins_path)
    want = pins.get(key)
    if want is None:
        if record is False or data is None or attest is None:
            raise PinError(f"descărcare nepinuită refuzată: {key} (SHA-256 {digest}); lipsește atestarea size/md5 "
                           f"de la sursă, nu pot înregistra un pin nou")
        check_attestation(data, attest)
        _write_recorded(recorded_path_for(pins_path), key, digest)
        print(f"[asset_pins] PIN NOU înregistrat (atestat size+md5): {key} = {digest}")
        return digest
    if want != digest:
        raise PinError(f"SHA-256 diferit pentru {key}: așteptat {want}, primit {digest}; fișier refuzat")
    return digest


def verify_file(key, path, pins_path=PINS_FILE, record=None, attest=None):
    """attest may be a callable (fetched lazily, only when the key is still unpinned)."""
    with open(path, "rb") as f:
        data = f.read()
    if callable(attest) and not is_pinned(key, pins_path):
        attest = attest()
    elif callable(attest):
        attest = None
    return check(key, sha256_bytes(data), pins_path, record, data, attest)


def fetch_verified(key, url, dest, pins_path=PINS_FILE, fetch=None, record=None, attest=None):
    """Download url, verify (pin, or size+md5 attestation for a first pin), then write dest (atomic replace).
    Nothing is written or recorded on failure."""
    if fetch is None:
        import urllib.request
        def fetch(u):
            return urllib.request.urlopen(urllib.request.Request(u, headers={"User-Agent": "anim3d-skill/1.0"}),
                                          timeout=120).read()
    data = fetch(url)
    check(key, sha256_bytes(data), pins_path, record, data, attest)
    os.makedirs(os.path.dirname(os.path.abspath(dest)), exist_ok=True)
    tmp = f"{dest}.part"
    try:
        with open(tmp, "wb") as f:
            f.write(data)
        os.replace(tmp, dest)
    finally:
        if os.path.exists(tmp):
            os.remove(tmp)
    return dest
