import json
from av_orchestrator_v2.cli import main


def test_register_and_barrier_cli(tmp_path, capsys):
    plan = tmp_path / "plan.json"
    plan.write_text(json.dumps({
        "plan_id": "cli-plan",
        "baseline_sha": "a" * 40,
        "tasks": [{
            "task_id": "task-a", "title": "Task A", "agent": "backend",
            "description": "Implement A", "dependencies": [], "owned_paths": ["src/a/"]
        }]
    }), encoding="utf-8")
    ledger = str(tmp_path / "ledger.sqlite3")
    assert main(["--ledger", ledger, "register", str(plan)]) == 0
    assert json.loads(capsys.readouterr().out)["registered"] is True
    assert main(["--ledger", ledger, "barrier", "--plan-id", "cli-plan"]) == 2
    assert json.loads(capsys.readouterr().out)["integration_barrier_open"] is False
