"""SHA-256 pinning for downloaded assets (HDRI, models). Fail closed.

A download is written to disk only after its SHA-256 matches the value pinned in asset_pins.json
(next to this script). Unpinned key = refusal. Recording a first pin is an explicit, owner-approved act:
set ANIM3D_PIN_RECORD=1 for ONE run, check the printed hash against the source, review the diff of
asset_pins.json and commit it. A mismatch is always refused, also in record mode.
Pure stdlib, no bpy: importable from Blender and from tests.
"""
import hashlib
import json
import os

# ANIM3D_PINS_FILE overrides the manifest path (tests only; the owner's shell does not set it).
PINS_FILE = os.environ.get("ANIM3D_PINS_FILE") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "asset_pins.json")


class PinError(Exception):
    pass


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def load_pins(path=PINS_FILE):
    try:
        with open(path, encoding="utf-8") as f:
            pins = json.load(f)
    except (OSError, ValueError) as e:
        raise PinError(f"manifestul de hash-uri lipsește sau e invalid ({path}): {e}")
    if not isinstance(pins, dict):
        raise PinError(f"manifest invalid (se aștepta un obiect JSON): {path}")
    return pins


def record_enabled():
    return os.environ.get("ANIM3D_PIN_RECORD") == "1"


def check(key, digest, pins_path=PINS_FILE, record=False):
    """Raise PinError unless digest matches the pin for key (or, in record mode, key is unpinned and gets pinned)."""
    pins = load_pins(pins_path)
    want = pins.get(key)
    if want is None:
        if not record:
            raise PinError(f"descărcare nepinuită refuzată: {key} (SHA-256 {digest}). Verifică sursa, apoi rulează o dată "
                           f"cu ANIM3D_PIN_RECORD=1 (aprobat de proprietar) și comite {os.path.basename(pins_path)}")
        pins[key] = digest
        with open(pins_path, "w", encoding="utf-8", newline="\n") as f:
            json.dump(pins, f, indent=2, sort_keys=True)
            f.write("\n")
        print(f"[asset_pins] PIN NOU înregistrat: {key} = {digest}")
        return digest
    if want != digest:
        raise PinError(f"SHA-256 diferit pentru {key}: așteptat {want}, primit {digest}; fișier refuzat")
    return digest


def verify_file(key, path, pins_path=PINS_FILE, record=False):
    with open(path, "rb") as f:
        return check(key, sha256_bytes(f.read()), pins_path, record)


def fetch_verified(key, url, dest, pins_path=PINS_FILE, fetch=None, record=None):
    """Download url, verify against the pin, then write dest (atomic replace). Nothing is written on failure."""
    if fetch is None:
        import urllib.request
        def fetch(u):
            return urllib.request.urlopen(urllib.request.Request(u, headers={"User-Agent": "anim3d-skill/1.0"}),
                                          timeout=120).read()
    data = fetch(url)
    check(key, sha256_bytes(data), pins_path, record_enabled() if record is None else record)
    os.makedirs(os.path.dirname(os.path.abspath(dest)), exist_ok=True)
    tmp = f"{dest}.part"
    with open(tmp, "wb") as f:
        f.write(data)
    os.replace(tmp, dest)
    return dest
