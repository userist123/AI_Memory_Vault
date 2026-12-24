"""Shutdown waits its timeout for running tasks, also when the PC clock is set back or forward meanwhile."""
import asyncio
import time

import pytest

from jarvis.agents import supervisor as module


@pytest.mark.parametrize("step", [-3600.0, 3600.0], ids=["one hour back", "one hour forward"])
def test_shutdown_waits_its_timeout(monkeypatch, step):
    real, offset = time.time, [0.0]
    monkeypatch.setattr(time, "time", lambda: real() + offset[0])
    cls = next(v for k, v in vars(module).items() if k.endswith("Supervisor") and hasattr(v, "shutdown"))

    async def run():
        boss = object.__new__(cls)
        boss._async_queue, boss._active_tasks, boss._running, boss._workers = asyncio.Queue(), {"busy": object()}, True, []
        boss._emit_telemetry = lambda *a, **k: None
        asyncio.get_running_loop().call_later(0.1, offset.__setitem__, 0, step)
        started = time.perf_counter()
        await asyncio.wait_for(boss.shutdown(timeout=0.5), timeout=5)
        return time.perf_counter() - started

    assert 0.45 <= asyncio.run(run()) < 2
