"""Descriptive analysis for 08_RESEARCH/RETRIEVAL/STUDIES_FROM_BOOKS_2026-12-24.md, from committed data only.

1. What if arm C of the QA ablation abstained whenever the best reranker score is below a threshold?
2. Where are the multi-hop questions lost: bridge note, answer note, or reading?

Exploratory: the questions were already seen, so no threshold printed here may be adopted without a
preregistered run on new questions. Usage: python 30_SCRIPTS/evaluation/reranker_answer_gate.py
"""
from __future__ import annotations

import json
import random
from collections import Counter
from pathlib import Path

EVALUATION = Path(__file__).resolve().parents[2] / "07_EVALUATION"
THRESHOLDS = (0.0, 0.02, 0.05, 0.10, 0.15, 0.20, 0.30, 0.50)
SPLITS, SEED, KEEP_CORRECT = 500, 20261224, 0.9


def load(relative: str):
    return json.loads((EVALUATION / relative).read_text(encoding="utf-8"))


def arm_c_labels(judge: int) -> dict[str, str]:
    labels = {j["pair_id"]: j["label"] for j in load(f"memory_qa_ablation/judge{judge}.json")["judgements"]}
    key = load("memory_qa_ablation/judge_key.json")
    return {v["case"]: labels[pair] for pair, v in key.items() if "C" in v["conditions"]}


def outcome(rows, threshold: float) -> tuple[int, int]:
    """(correct, wrong) among answerable questions whose best score reaches the threshold."""
    kept = [r["label"] for r in rows if r["score"] >= threshold and not r["abstain"]]
    return kept.count("CORRECT"), kept.count("INCORRECT")


def split_estimate(rows) -> dict[str, tuple[float, float, float]]:
    """Threshold tuned on one half, applied to the other; median, p5 and p95 over random splits."""
    rng, runs = random.Random(SEED), []
    for _ in range(SPLITS):
        shuffled = rows[:]
        rng.shuffle(shuffled)
        half = len(shuffled) // 2
        correct = wrong = 0
        for tune, test in ((shuffled[:half], shuffled[half:]), (shuffled[half:], shuffled[:half])):
            floor = KEEP_CORRECT * outcome(tune, 0.0)[0]
            threshold = max(t for t in [0.0, *(r["score"] for r in tune)] if outcome(tune, t)[0] >= floor)
            c, w = outcome(test, threshold)
            correct, wrong = correct + c, wrong + w
        runs.append((correct, wrong))
    pick = lambda values: tuple(sorted(values)[int(len(values) * q)] for q in (0.5, 0.05, 0.95))
    return {"correct": pick([r[0] for r in runs]), "wrong": pick([r[1] for r in runs])}


def main() -> None:
    cases = load("retrieval_benchmark_v3/retrieval_benchmark_v3.json")
    cases = cases if isinstance(cases, list) else cases["cases"]
    ranking = load("reranker_experiment/runs/bge_fp16_r1.json")["by_k"]["50"]["rankings"]
    served = load("reranker_experiment/served/bge_fp16_r1_k50.json")["served"]
    for judge in (1, 2):
        labels = arm_c_labels(judge)
        rows = [{"score": max(ranking[c["id"]]["scores"], default=0.0), "label": labels[c["id"]],
                 "abstain": c["abstain"], "language": c["language"]} for c in cases]
        print(f"judge {judge}: threshold -> (correct, wrong)", {t: outcome(rows, t) for t in THRESHOLDS})
        for language in ("ro", "en"):
            subset = [r for r in rows if r["language"] == language]
            print(f"  {language}", {t: outcome(subset, t) for t in THRESHOLDS})
        print("  held-out half, (median, p5, p95):", split_estimate(rows))
    labels, table = arm_c_labels(1), Counter()
    for c in (c for c in cases if c["class"] == "multi_hop"):
        ids, gold = set(served[c["id"]]["ids"]), set(c["gold_relevant_notes"])
        table[(bool(gold & ids), bool((set(c["hops"]) - gold) & ids), labels[c["id"]])] += 1
    print("multi_hop: (answer note served, bridge note served, label) -> n")
    for state, n in sorted(table.items()):
        print("  ", state, n)


if __name__ == "__main__":
    main()
