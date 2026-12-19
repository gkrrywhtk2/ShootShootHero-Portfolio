# Unity Editor에서 몬스터 스폰과 반환 비용을 측정하는 도구

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화

## 1. 왜 사용했는가?

슛슛 히어로는 몬스터가 무리 지어 등장하는 모바일 디펜스 게임입니다. 처치한 몬스터의 오브젝트를 풀에 돌려보내고, 다음 몬스터가 등장할 때 다시 꺼내 씁니다.

직접 플레이하면서 성능을 비교하면 매번 적을 처치하는 순서와 시점이 달라집니다. 또 풀에서 몬스터를 꺼내는 시간이 줄어도, 돌려보낼 때 그만큼 일이 늘면 한 프레임의 처리 시간은 그대로일 수 있습니다.

그래서 Unity Editor에서 **매번 같은 순서와 횟수로 몬스터를 교체하는 테스트**를 만들었습니다. 몬스터 한 마리를 꺼내 배치하는 비용과, 반환까지 포함한 한 프레임의 비용을 따로 기록했습니다.

## 2. 어떻게 구현했는가?

### 전투 중 몬스터 수를 일정하게 유지했습니다

몬스터 100마리를 배치한 뒤, 한 마리를 비활성화해 풀에 돌려보내고 새 위치에 한 마리를 다시 배치했습니다. 이 작업을 한 프레임에 10번씩 반복했습니다. 첫 프레임에는 1~10번째 몬스터를, 다음 프레임에는 11~20번째 몬스터를 교체해 10프레임이면 100마리가 한 번씩 바뀝니다.

이렇게 하면 전투에 참여하는 몬스터 수와 프레임당 스폰 횟수가 일정합니다. 실제 등장 간격을 반영한 실험에는 한 웨이브에 115마리가 나오는 스테이지의 배치 데이터를 사용했습니다.

### 스폰 1회와 게임 루프 한 프레임을 따로 측정했습니다

| 측정 구간 | 포함한 작업 |
| --- | --- |
| 스폰 1회 | 풀에서 오브젝트 탐색, 몬스터 데이터 적용, 활성화, 웨이브 등록 |
| 한 프레임의 게임 루프 | 몬스터 반환과 스폰, 물리 처리, 게임 로직, 측정 도구의 일부 작업 |

Unity의 `PlayerLoop`에서 `FixedUpdate` 직전부터 `PreLateUpdate` 직후까지를 한 프레임의 측정 구간으로 정했습니다. GPU 렌더링 완료나 다음 프레임을 기다리는 시간은 제외했습니다.

각 구간의 시작과 끝에서 시간과 관리 메모리 할당량의 차이를 구했습니다. **할당량**은 그동안 새로 할당한 메모리 크기입니다. 힙에 남은 용량이나 GC 실행 횟수는 따로 측정해야 합니다.

<details>
<summary>측정 코드 보기 · 몬스터 교체, 스폰 호출, 게임 루프, 할당량 검증</summary>

목록에서 한 마리를 비활성화하고 해당 위치에 다시 배치한 몬스터를 기록합니다. 목록 끝에 도달하면 첫 번째 몬스터부터 반복합니다.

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

`SetActive(false)`로 반환을 마친 후, 새 위치에서 스폰 함수를 호출하는 동안의 시간과 할당량을 따로 누적했습니다. 스폰 이후 테스트 도구가 생존 여부를 확인하고 이벤트를 연결하는 작업은 이 값에서 제외했습니다. 스테이지 데이터를 재현할 때는 화면 밖의 등장 위치를 정하는 스폰 함수를 사용합니다.

```csharp
long bytes = EditorBenchmark.Allocated;
long begin = Stopwatch.GetTimestamp();
GameObject instance = wave
    ? spawner.SpawnAtRandomTopOffscreenPosition(stats)
    : spawner.Spawn(stats, position, Quaternion.identity);
SpawnTicks += Stopwatch.GetTimestamp() - begin;
SpawnBytes += EditorBenchmark.Allocated - bytes;
```

메인 스레드에서 물리 처리 직전과 `PreLateUpdate` 직후에 측정 지점을 추가했습니다. 첫 지점에서 몬스터를 교체하기 직전의 값을 읽고 두 번째 지점에서 차이를 구했습니다.

```csharp
var phases = new List<PlayerLoopSystem>(current.subSystemList);
int first = phases.FindIndex(p => p.type == typeof(UnityEngine.PlayerLoop.FixedUpdate));
int last = phases.FindIndex(p => p.type == typeof(UnityEngine.PlayerLoop.PreLateUpdate));
if (first < 0 || last < first) throw new InvalidOperationException("Incompatible PlayerLoop.");
phases.Insert(last + 1, new PlayerLoopSystem { type=typeof(EndSample), updateDelegate=After });
phases.Insert(first, new PlayerLoopSystem { type=typeof(StartSample), updateDelegate=Before });
current.subSystemList = phases.ToArray();
```

할당량이 0으로 표시될 때 카운터가 작동하지 않는 경우를 걸러내기 위해, 측정 전에 크기를 아는 배열을 하나 생성했습니다. 16,384 B 배열을 만들자 Unity의 `GC Allocated In Frame` 카운터가 16,416 B 증가했습니다. 이후 각 구간에서 `ProfilerRecorder.CurrentValue`의 증가분을 기록했습니다.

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

</details>

### 코드 변경 전후의 작업량을 맞췄습니다

스폰이 없는 다섯 가지 조건도 함께 측정했습니다. 예를 들어 몬스터 100마리가 계속 이동하는 조건과 100마리 중 10마리를 매 프레임 교체하는 조건을 구분했습니다. 시뮬레이션 간격이나 스폰 횟수가 목표와 다르면 실행을 중단했습니다.

<details>
<summary>7개 테스트 조건과 실행 환경, 통계 계산식 보기</summary>

첫 열은 원본 CSV에서 같은 실험을 찾을 때 쓰는 이름입니다.

| 시나리오 | 회차당 작업 | 확인하려는 것 |
|---|---|---|
| Idle | 빈 씬 | 에디터와 측정 도구의 기본 비용 |
| Normal | 이동하는 몬스터 30마리, 피격 900회 | 소규모 전투 |
| Heavy | 이동하는 몬스터 100마리, 피격 900회 | Spawn과 같은 개체 수를 유지하는 비용 |
| Stress | 이동하는 몬스터 200마리, 피격 900회 | 개체가 많을 때의 변동 |
| **Spawn** | **100마리 중 매 프레임 10마리씩 총 36,000회 스폰** | **반환과 재사용의 반복 비용** |
| Skill | 고정 몬스터 30마리, 번개 장판 5개 유지, 피해 2,880회 | 스폰이 없는 스킬 처리 비용 |
| **Wave2_6** | **2-6 스테이지의 20번째 웨이브에서 115마리를 10구간으로 분할 배치** | **실제 등장 데이터에서도 개선이 유지되는지 확인** |

- **실행 환경** · 2026.12.18, Unity Editor 6000.3.13f1 배치 모드, macOS 26.6.2, Apple M5, 32 GiB, Metal. 빌드 대상은 Android로 설정했습니다.
- **씬과 시간** · URP 2D 템플릿 씬에 게임의 몬스터 프리팹을 배치했습니다. 렌더 텍스처 540 × 960, 난수 시드 12345, `captureDeltaTime` 1/60초, 게임 배속 1.5배로 고정했습니다. 시뮬레이션은 프레임당 0.025초 진행됩니다.
- **기록 범위** · 일반 조건은 600프레임 예열 후 3,600프레임을 기록했습니다. 스테이지 배치 실험은 한 웨이브에 해당하는 800프레임을 예열하고 다음 800프레임을 기록했습니다.
- **비교 기준** · 프레임 순서, 활성 몬스터 수, 스폰 수, 피해 이벤트 수, 장판 수와 생성 수, 렌더 콜백 수를 최적화 전과 대조했습니다.

| 지표 | 한 회차의 계산식 |
|---|---|
| 스폰당 시간(µs) | 스폰 구간 시간 합계(ms) × 1,000 ÷ 총 스폰 수 |
| 스폰당 할당량(B) | 스폰 구간 할당량 합계 ÷ 총 스폰 수 |
| 루프의 프레임당 할당량(B) | 전체 측정 루프 할당량 합계 ÷ 기록한 프레임 수 |
| 루프 P99(ms) | 프레임 시간을 오름차순으로 정렬한 뒤 `ceil(0.99 × 프레임 수)`번째 값 |

각 조건을 5회 반복한 뒤 회차별 통계의 중앙값으로 비교했습니다. 스폰 1회의 비용은 실제 스폰 횟수로 나눠 계산했습니다. P99는 한 회차에서 측정한 프레임 처리 시간의 99번째 백분위수입니다.

</details>

## 3. 어떤 결과를 얻었는가?

최적화 전부터 여섯 단계의 수정까지 총 7개 버전에서 7개 조건을 각각 5회 실행했습니다. 예열을 제외한 **245회, 784,000프레임**을 대조해 버전마다 같은 프레임에서 같은 양의 작업을 수행했음을 확인했습니다.

두 구간을 따로 잰 효과는 마지막 최적화에서 드러났습니다. 이 단계에서는 몬스터를 꺼낼 때의 렌더러 초기화와 반환할 때의 상태이상 해제 및 파티클 정리를 함께 개선했습니다. 스폰 1회의 할당량은 76 B 줄어 한 프레임에 10번이면 약 760 B가 감소했습니다. **반환까지 포함한 측정 구간에서는 프레임당 약 1,960 B가 줄었습니다.**

[검증 코드](../Data/verify.py) · [회차별 결과](../Data/runs.csv) · [전체 결과와 재계산 방법](Results.md)

---

[전체 문서](../README.md)　·　[Queue 기반 오브젝트 풀링](ObjectPooling.md)
