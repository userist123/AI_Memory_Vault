"""A change of the PC clock (summer time, time sync) must not stretch or cut a wait, nor age a cache entry."""
import importlib
import sys
import time
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "30_SCRIPTS" / "evaluation"))
HOUR = 3600.0


@pytest.fixture(params=[-HOUR, HOUR], ids=["one hour back", "one hour forward"])
def clock_step(request, monkeypatch):
    """Returns a function that steps the wall clock; time.monotonic stays as it is."""
    real, offset = time.time, [0.0]
    monkeypatch.setattr(time, "time", lambda: real() + offset[0])
    return lambda: offset.__setitem__(0, request.param)


def test_cache_entry_lives_exactly_its_ttl(clock_step, monkeypatch):
    pipeline = importlib.import_module("products.xau_kinetic.engine.financial_ingestion.pipeline")
    now = [100.0]
    monkeypatch.setattr(time, "monotonic", lambda: now[0])
    monkeypatch.delattr(time, "CLOCK_BOOTTIME", raising=False)
    cache = pipeline.MarketCache(default_ttl_seconds=300)
    cache.set("price", "v1")
    cache.set("short", "v2", ttl=10)
    clock_step()
    now[0] += 5
    assert (cache.get("price"), cache.get("short"), cache.size()) == ("v1", "v2", 2)
    now[0] += 6
    assert (cache.get("price"), cache.get("short")) == ("v1", None)
    now[0] += 290
    assert (cache.get("price"), cache.size()) == (None, 0)


def test_cache_counts_the_time_the_pc_sleeps(monkeypatch):
    pipeline = importlib.import_module("products.xau_kinetic.engine.financial_ingestion.pipeline")
    since_boot = [100.0]
    monkeypatch.setattr(time, "monotonic", lambda: 100.0)  # Linux: stands still during suspend
    monkeypatch.setattr(time, "CLOCK_BOOTTIME", 7, raising=False)
    monkeypatch.setattr(time, "clock_gettime", lambda clock: since_boot[0], raising=False)
    cache = pipeline.MarketCache(default_ttl_seconds=300)
    cache.set("price", "v1")
    since_boot[0] += 3600
    assert cache.get("price") is None


@pytest.mark.parametrize("wait", ["wait_event", "pump"])
def test_browser_wait_keeps_its_length(clock_step, monkeypatch, wait):
    benchmark = importlib.import_module("frontend_design_benchmark")
    now, polls = [50.0], []
    monkeypatch.setattr(time, "monotonic", lambda: now[0])

    class Page:
        events = []

        def _recv(self, seconds):
            polls.append(seconds)
            now[0] += 0.25
            if len(polls) == 2:
                clock_step()
            assert len(polls) < 50, "still waiting long after the limit"

    if wait == "wait_event":
        assert benchmark.CDP.wait_event(Page(), "never", timeout=2) is False
    else:
        benchmark.CDP.pump(Page(), 2)
    assert len(polls) == 8
