# 01　Unity Editor 전투 성능 벤치마크

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화　/　측정 설계

몬스터를 다시 꺼내는 시간을 줄여도 반환 시점에 같은 비용이 들면 플레이어가 체감할 이득은 작습니다. 그래서 **스폰 호출 한 번**과 **반환까지 포함한 게임 루프 한 프레임**을 따로 기록하는 도구를 만들었습니다.

Unity Editor에서 초기 버전 V0부터 최종 버전 V6까지 같은 도구로 7개 시나리오를 각각 5회 실행했습니다. 예열을 제외한 **245회, 784,000프레임**의 작업량을 대조했습니다.

## 매 프레임 같은 작업을 반복하는 방법

기준 시나리오 `Spawn`에서는 먼저 100마리를 배치합니다. 매 프레임 10마리를 한 마리씩 비활성화하고 같은 슬롯에 새 위치를 정해 다시 스폰합니다. 매번 같은 10마리만 재사용하는 편향을 피하려고 100개 슬롯을 순환합니다. 한 바퀴에 10프레임이 걸립니다.

**`MonsterFixture.cs` · `Step`의 반복 재사용 분기**

```csharp
if (recycle)
{
    for (int i = 0; i < Mathf.Min(10, targets.Length); i++)
    {
        targets[cursor].gameObject.SetActive(false);
        Active--;
        Place(cursor);
        cursor = (cursor + 1) % targets.Length;
    }
    return;
}
```

`Place`는 위치를 정한 뒤 아래의 `Spawn`을 호출합니다. `SetActive(false)`는 그보다 먼저 실행되므로 이때 일어나는 반환 작업은 루프 측정에만 들어갑니다.

## 스폰과 루프를 구분해 기록하기

**`MonsterFixture.cs` · `Spawn`의 시간 및 할당량 기록**

```csharp
long bytes = EditorBenchmark.Allocated;
long begin = Stopwatch.GetTimestamp();
GameObject instance = wave
    ? spawner.SpawnAtRandomTopOffscreenPosition(stats)
    : spawner.Spawn(stats, position, Quaternion.identity);
SpawnTicks += Stopwatch.GetTimestamp() - begin;
SpawnBytes += EditorBenchmark.Allocated - bytes;
```

스폰 구간은 재사용할 인스턴스를 찾고 데이터를 적용한 뒤 활성화하고 웨이브에 등록한 뒤 스폰 함수가 반환될 때까지입니다. 호출이 끝난 뒤 벤치마크가 수행하는 생존 확인과 이벤트 연결은 이 수치에서 빠집니다. 스테이지 실험에서는 화면 밖 위치를 정하는 스폰 함수를 호출합니다.

**`EditorBenchmark.cs` · 메인 스레드의 측정 시작점과 종료점**

```csharp
var phases = new List<PlayerLoopSystem>(current.subSystemList);
int first = phases.FindIndex(p => p.type == typeof(UnityEngine.PlayerLoop.FixedUpdate));
int last = phases.FindIndex(p => p.type == typeof(UnityEngine.PlayerLoop.PreLateUpdate));
if (first < 0 || last < first) throw new InvalidOperationException("Incompatible PlayerLoop.");
phases.Insert(last + 1, new PlayerLoopSystem { type=typeof(EndSample), updateDelegate=After });
phases.Insert(first, new PlayerLoopSystem { type=typeof(StartSample), updateDelegate=Before });
current.subSystemList = phases.ToArray();
```

`Before`에서 시나리오 처리를 시작하기 직전에 시각과 할당량을 읽고 `After`에서 차이를 구합니다. 이 구간에는 반환과 스폰, 물리 처리, 게임 로직, 측정 도구의 일부 작업이 들어갑니다. GPU 렌더링 완료나 다음 프레임까지 기다리는 시간은 포함하지 않습니다.

<details>
<summary>할당량 카운터가 정상 작동하는지 확인한 코드</summary>

`EditorBenchmark.cs`에서 Unity의 `GC Allocated In Frame` 카운터를 열고, 측정 전에 크기를 아는 배열을 한 번 생성합니다.

```csharp
gcFrame = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
// Mono can report 0 for GC.GetAllocatedBytesForCurrentThread in this Editor.
// Check Unity's allocation counter against a known managed allocation BEFORE sampling.
if (!gcFrame.Valid) throw new InvalidOperationException("GC allocation counter unavailable.");
long initial = Allocated;
var probe = new byte[16384];
long probeDelta = Allocated - initial;
GC.KeepAlive(probe);
if (probeDelta < 16384) throw new InvalidOperationException("Allocation counter did not detect the test array.");
```

16,384바이트 배열을 생성했을 때 카운터가 16,416바이트 증가했습니다. 이후 각 구간에서 `ProfilerRecorder.CurrentValue`의 증가분을 기록했습니다. 이 값은 구간 중 새로 할당한 관리 메모리를 나타냅니다. 수집 횟수와 힙에 남은 용량은 별도 지표입니다.

</details>

## 시나리오와 측정 조건

| 시나리오 | 회차당 작업 | 확인하려는 것 |
|---|---|---|
| Idle | 빈 씬 | 에디터와 측정 도구의 기본 비용 |
| Normal | 이동하는 몬스터 30마리, 피격 900회 | 소규모 전투 |
| Heavy | 이동하는 몬스터 100마리, 피격 900회 | Spawn과 같은 개체 수를 유지하는 비용 |
| Stress | 이동하는 몬스터 200마리, 피격 900회 | 개체가 많을 때의 변동 |
| **Spawn** | **100마리 중 매 프레임 10마리씩 총 36,000회 스폰** | **반환과 재사용의 반복 비용** |
| Skill | 고정 몬스터 30마리, 번개 장판 5개 유지, 피해 2,880회 | 스폰이 없는 스킬 처리 비용 |
| **Wave2_6** | **2-6 스테이지의 20번째 웨이브에서 115마리를 10구간으로 분할 배치** | **실제 등장 데이터에서도 개선이 유지되는지 확인** |

- **실행 환경**　2026.12.18 · Unity Editor 6000.3.13f1 배치 모드 · macOS 26.6.2 · Apple M5 · 32 GiB · Metal. 활성 빌드 대상은 Android입니다.
- **씬과 시간**　URP 2D 템플릿 씬에 게임의 몬스터 프리팹을 배치했습니다. 렌더 텍스처 540 × 960, 난수 시드 12345, `captureDeltaTime` 1/60초, 게임 배속 1.5배로 고정했습니다. 이때 시뮬레이션은 프레임당 0.025초 진행됩니다.
- **표본**　일반 시나리오는 600프레임 예열 후 3,600프레임을 기록했습니다. Wave2_6은 웨이브 한 주기인 800프레임을 예열하고 다음 800프레임을 기록했습니다.

## 비교 조건과 집계

시뮬레이션 간격이 틀어지거나 스폰 횟수가 목표와 다르면 실행을 중단했습니다. 측정 후에는 모든 버전에서 프레임 순서와 활성 몬스터 수, 스폰 수, 피해 이벤트 수, 장판 수, 장판 생성 수, 렌더 콜백 수가 V0와 같은지 확인했습니다.

| 지표 | 한 회차의 계산식 |
|---|---|
| 스폰당 시간(µs) | 스폰 구간 시간 합계(ms) × 1,000 ÷ 총 스폰 수 |
| 스폰당 할당량(B) | 스폰 구간 할당량 합계 ÷ 총 스폰 수 |
| 루프의 프레임당 할당량(B) | 전체 측정 루프 할당량 합계 ÷ 기록한 프레임 수 |
| 루프 P99(ms) | 프레임 시간을 오름차순으로 정렬한 뒤 `ceil(0.99 × 프레임 수)`번째 값 |

버전별 대표값은 각 회차에서 지표를 구한 뒤 **5개 값의 중앙값**을 사용했습니다. 스폰이 없는 프레임이 많은 Wave2_6에서도 스폰당 비용은 실제 호출 횟수로 나눴습니다.

[검증 코드](../Data/verify.py) · [회차별 결과](../Data/runs.csv) · [전체 결과와 재계산 방법](Results.md)

---

[개요](../README.md)　·　다음 [02　재사용 순서에 따라 달라지던 스폰 시간](ObjectPooling.md)
