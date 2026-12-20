# ListPool로 GetComponentsInChildren의 반복 할당 줄이기

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화

## 1. 몬스터 한 마리를 재사용할 때 배열이 세 개씩 생긴 이유

웨이브마다 몬스터를 새로 생성하는 비용을 줄이려고, 처치한 몬스터의 오브젝트를 [오브젝트 풀](ObjectPooling.md)에 돌려보냈다가 다음 스폰 때 재사용했습니다.

슛슛 히어로에서는 여러 종류의 몬스터가 하나의 프리팹을 공유합니다. 예를 들어 공격을 세 번까지 막는 몬스터로 쓰던 오브젝트를 일반 몬스터로 재사용하려면, 남아 있던 방어 횟수를 0으로 초기화해야 합니다.

이런 전투 상태를 초기화하기 위해 `GetComponentsInChildren`으로 몬스터 본체와 자식 오브젝트에 붙은 스크립트를 조회했습니다. 상태이상 이펙트처럼 몬스터 아래에 있는 자식 오브젝트의 레이어를 지정할 때도 같은 메서드로 `Transform`을 조회했습니다.

기존에는 호출할 때마다 조회 결과를 담는 배열이 새로 생겼습니다. 스폰 코드와 몬스터 내부에서 같은 특성을 두 번 초기화하는 경우에는 **스크립트 조회로 `MonoBehaviour[]` 두 개, 레이어 지정으로 `Transform[]` 한 개가 할당됐습니다.**

## 2. 왜 컴포넌트 목록을 캐싱하지 않았나?

처음 조회한 목록을 캐싱해 두면 나중에 추가된 특성을 놓칩니다. 예를 들어 공격을 막는 특성이 뒤늦게 붙었다면, 같은 오브젝트를 일반 몬스터로 재사용할 때도 방어 횟수가 남을 수 있습니다.

그래서 특성 초기화를 한 곳으로 모아 스폰마다 한 번만 조회하도록 했습니다. **조회 결과는 Unity의 `ListPool`에서 빌린 리스트에 담고, 초기화가 끝나면 즉시 반환했습니다.**

| 스폰 1회 기준 | Before | After |
|---|---|---|
| 특성 초기화 | 조회 2회, 배열 2개 생성 | 조회 1회, `List<MonoBehaviour>` 재사용 |
| 레이어 지정 | 조회 1회, 배열 1개 생성 | 조회 1회, `List<Transform>` 재사용 |
| 두 작업에서 새로 만든 결과 배열 | **3개** | **0개** |

<details>
<summary>Before / After 코드 · 비활성 자식까지 포함해 특성 초기화하기</summary>

**Before** · 배열을 반환하는 메서드를 호출할 때마다 새 결과 배열이 필요했습니다.

```csharp
MonoBehaviour[] behaviours = monsterObject.GetComponentsInChildren<MonoBehaviour>(true);
```

**After** · 두 곳에 있던 초기화 코드를 한 곳으로 모았습니다. 첫 번째 인수에 `true`를 넘겨 비활성 자식도 조회합니다. 메서드를 벗어나면 `using`으로 빌린 리스트가 풀에 반환됩니다.

```csharp
internal static void ResetTraitRuntimes(GameObject spawnRoot)
{
    // Traits can be added at runtime or live outside a nested MonsterRuntime.
    using var lease = ListPool<MonoBehaviour>.Get(out var behaviours);
    spawnRoot.GetComponentsInChildren(true, behaviours);
    foreach (MonoBehaviour behaviour in behaviours)
    {
        if (behaviour is IMonsterTraitRuntime traitRuntime)
        {
            traitRuntime.ResetTraitRuntime();
        }
    }
}
```

레이어를 지정할 때도 같은 방식으로 `ListPool<Transform>`에서 빌린 리스트를 넘겼습니다.

```csharp
using var lease = ListPool<Transform>.Get(out var childTransforms);
monsterObject.GetComponentsInChildren(true, childTransforms);
```

표에서 센 것은 두 작업에서 새로 만든 **조회 결과 배열**입니다. 풀에 여분의 리스트가 없거나 리스트의 내부 용량이 부족하면 추가 할당이 발생할 수 있습니다.

</details>

## 3. 첫 스폰 이후에 추가한 특성도 초기화될까?

[PlayMode 테스트](../Data/playmode-v6.csv)에서 몬스터를 풀에 반납한 뒤 비활성 자식 오브젝트에 공격을 3번 막는 특성을 추가했습니다. 같은 오브젝트를 일반 몬스터로 다시 꺼내자 자식은 비활성 상태를 유지했고, **남은 방어 횟수는 3회에서 0회로 초기화됐습니다.**

<details>
<summary>단계별 측정 기록 · 컴포넌트 조회 개선 전후 (V1 → V2)</summary>

Unity Editor에서 몬스터 100마리를 유지하며 매 프레임 10마리씩 풀에 반환하고 다시 배치했습니다. 두 버전 모두 큐로 몬스터를 재사용했고, [같은 조건](Benchmark.md)에서 5회씩 측정해 회차별 평균의 중앙값을 비교했습니다.

| 반복 부하 테스트 | Before (V1) | After (V2) |
|---|---:|---:|
| 스폰 1회당 관리 메모리 할당량 | 1,786.16 B | 868.12 B |
| 반환과 스폰을 포함한 게임 루프의 프레임당 할당량 | 21,444.88 B | 12,264.89 B |

스폰당 할당량은 **918.04 B** 줄었습니다. 이 수치에는 리스트 재사용, 중복 초기화 제거, 보스 전용 콜라이더 조회를 `TryGetComponent`로 바꾼 효과가 모두 포함됩니다. `ListPool`만 적용했을 때의 감소량은 따로 측정하지 않았습니다.

[구간별 진단 기록](../Data/v1-diagnostic.csv) · [회차별 측정값](../Data/runs.csv) · [전체 최적화 과정 그래프](../Images/allocations.svg)

</details>

---

[개요](../README.md)　·　[오브젝트 풀링](ObjectPooling.md)　·　다음 [전체 결과와 검증 범위](Results.md)
