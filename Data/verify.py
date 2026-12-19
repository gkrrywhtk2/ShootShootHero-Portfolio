"""Python 3.9+ · 프레임별 작업량을 대조하고 회차별 측정치와 버전별 중앙값을 재계산한다."""

import csv
import gzip
from itertools import islice, product
from math import ceil, fsum, isclose
from operator import itemgetter
from pathlib import Path
from statistics import median

DATA = Path(__file__).resolve().parent
VERSIONS = [f"V{i}" for i in range(7)]
SCENARIOS = "Idle Normal Heavy Stress Spawn Skill Wave2_6".split()
RUNS = "12345"
key = itemgetter("version", "scenario", "run")
workload = itemgetter("index", "active", "spawned", "hits", "areas", "casts", "renders")


def summarize(rows):
    n = len(rows)
    spawned = sum(int(r["spawned"]) for r in rows)
    loops = sorted(float(r["loopMs"]) for r in rows)
    # 스폰이 없는 프레임이 섞여 있어도 분모는 실제 스폰 횟수다.
    return {
        "frames": n,
        "spawned": spawned,
        "msPerSpawn": fsum(float(r["spawnMs"]) for r in rows) / spawned if spawned else None,
        "bytesPerSpawn": sum(int(r["spawnBytes"]) for r in rows) / spawned if spawned else None,
        "meanLoopMs": fsum(loops) / n,
        "p99LoopMs": loops[ceil(0.99 * n) - 1],
        "allocBytesPerFrame": sum(int(r["alloc"]) for r in rows) / n,
        "collections": sum(int(r["collections"]) for r in rows),
        "meanIntervalMs": fsum(float(r["intervalMs"]) for r in rows) / n,
    }


def verify(frames, summaries):
    baseline, results = {}, {}
    for trial in product(VERSIONS, SCENARIOS, RUNS):
        version, scenario, run = trial
        count = 800 if scenario == "Wave2_6" else 3600
        rows = list(islice(frames, count))
        expected = next(summaries, None)
        if len(rows) != count or not expected or key(expected) != trial:
            raise ValueError(f"{trial} 측정 수 또는 회차 순서 불일치")
        for i, row in enumerate(rows):
            if key(row) != trial or int(row["index"]) != i:
                raise ValueError(f"{trial} 프레임 순서 불일치 ({i})")
            if version == "V0":
                baseline[scenario, run, i] = workload(row)
            elif workload(row) != baseline[scenario, run, i]:
                raise ValueError(f"{trial} V0와 작업량 불일치 ({i})")

        stats = summarize(rows)
        for name, value in stats.items():
            # 원본 요약 CSV는 소수점 아래 최대 9자리로 반올림했다.
            saved = expected[name]
            if value is None and saved == "":
                continue
            if value is None or not saved or not isclose(value, float(saved), rel_tol=0, abs_tol=1e-9):
                raise ValueError(f"{trial} {name} 계산값 {value}, 저장값 {saved}")
        stats["zeroFrames"] = sum(int(r["spawned"]) > 0 and int(r["spawnBytes"]) == 0 for r in rows)
        stats["spawnFrames"] = sum(int(r["spawned"]) > 0 for r in rows)
        results[trial] = stats
    if next(frames, None) is not None or next(summaries, None) is not None:
        raise ValueError("예상 범위를 벗어난 추가 기록")
    return results


def report(results):
    print(f"검증 완료 · {len(results)}회 · {sum(r['frames'] for r in results.values()):,}프레임")
    for scenario in ("Spawn", "Wave2_6"):
        print(f"\n{scenario} · 회차별 통계 5개의 중앙값")
        print("      B/spawn  µs/spawn    B/frame  meanLoop(ms)  p99Loop(ms)")
        for version in VERSIONS:
            runs = [results[version, scenario, run] for run in RUNS]
            b, ms, alloc, mean, p99 = (
                median(r[field] for r in runs)
                for field in ("bytesPerSpawn", "msPerSpawn", "allocBytesPerFrame", "meanLoopMs", "p99LoopMs")
            )
            print(f"{version} {b:10.2f} {ms * 1000:9.2f} {alloc:10.2f} {mean:13.3f} {p99:12.3f}")
        v6 = [results["V6", scenario, run] for run in RUNS]
        print(f"V6 스폰 구간 0 B 프레임 · {sum(r['zeroFrames'] for r in v6):,} / "
              f"{sum(r['spawnFrames'] for r in v6):,} (총 {sum(r['spawned'] for r in v6):,}회 스폰)")


if __name__ == "__main__":
    with gzip.open(DATA / "frames.csv.gz", "rt", encoding="ascii", newline="") as frames, \
            (DATA / "runs.csv").open(encoding="ascii", newline="") as runs:
        report(verify(csv.DictReader(frames), csv.DictReader(runs)))
