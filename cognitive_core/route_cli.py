"""Shim: `python -m cognitive_core.route_cli` runs routing/route_cli.py from the repository root."""
from __future__ import annotations

import sys
from pathlib import Path

_PKG_DIR = str(Path(__file__).resolve().parent.parent / "03_IMPLEMENTATION" / "packages")
if _PKG_DIR not in sys.path:
    sys.path.insert(0, _PKG_DIR)

from routing.route_cli import main  # noqa: E402

if __name__ == "__main__":
    sys.exit(main())
