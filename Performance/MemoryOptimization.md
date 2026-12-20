# ListPool로 GetComponentsInChildren의 반복 할당 줄이기

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화

## 1. 몬스터 한 마리를 재사용할 때 배열이 세 개씩 생긴 이유

웨이브마다 몬스터를 새로 생성하는 비용을 줄이려고, 처치한 몬스터의 오브젝트를 [오브젝트 풀](ObjectPooling.md)에 돌려보냈다가 다음 스폰 때 재사용했습니다.

슛슛 히어로에서는 여러 종류의 몬스터가 하나의 프리팹을 공유합니다. 예를 들어 공격을 세 번까지 막는 몬스터로 쓰던 오브젝트를 일반 몬스터로 재사용하려면, 남아 있던 방어 횟수를 0으로 초기화해야 합니다.

이런 전투 상태를 초기화하기 위해 `GetComponentsInChildren`으로 몬스터 본체와 자식 오브젝트에 붙은 스크립트를 조회했습니다. 상태이상 이펙트처럼 몬스터 아래에 있는 자식 오브젝트의 레이어를 지정할 때도 같은 메서드로 `Transform`을 조회했습니다.

기존에는 호출할 때마다 조회 결과를 담는 배열이 새로 생겼습니다. 스폰 코드와 몬스터 내부에서 같은 특성을 두 번 초기화하는 경우에는 **스크립트 조회로 `MonoBehaviour[]` 두 개, 레이어 지정으로 `Transform[]` 한 개가 할당됐습니다.**

## 2. ListPool로 줄인 메모리 할당량

첫 스폰 때 찾은 컴포넌트 목록을 계속 쓰면 나중에 추가된 특성이 초기화에서 빠집니다. 그래서 중복된 특성 조회만 없애고, 스폰할 때마다 자식 오브젝트를 다시 확인했습니다.

몬스터 한 마리에서 스크립트와 `Transform`을 한 번씩 조회할 때, 결과 배열 두 개에 192 B가 할당됐습니다. 같은 조건에서 **Unity의 `ListPool`로 결과 리스트를 재사용하자 두 조회의 할당량이 192 B에서 0 B로 줄었습니다.**

![몬스터 한 마리 기준 기존 조회 304 B, 중복 조회 제거 후 192 B, 같은 두 조회에 ListPool 적용 후 0 B](../Images/listpool-lookups.svg)

*Unity Editor에서 리스트를 미리 확보한 뒤 컴포넌트 조회 구간만 측정했습니다. 풀에 여분의 리스트가 없거나 용량이 부족하면 추가 할당이 발생할 수 있습니다.*

<details>
<summary>측정 조건과 회차별 결과 보기</summary>

아래 3번의 스폰 전체 측정과 별도로, `GetComponentsInChildren`의 결과를 받는 방식만 바꿔 비교했습니다. 게임에서 쓰는 프리팹으로 몬스터 100마리를 생성해 풀에 반환한 뒤 한 마리씩 순서대로 조회했습니다. 비활성 자식까지 포함해 한 마리당 `MonoBehaviour` 10개와 `Transform` 6개를 찾았고, 두 방식에서 조회한 컴포넌트와 순서가 모두 일치했습니다.

| 몬스터 한 마리 기준 | 결과 배열 생성 | 리스트 재사용 |
|---|---:|---:|
| 특성 초기화용 `MonoBehaviour` 조회 1회 | 112 B | 0 B |
| 레이어 지정용 `Transform` 조회 1회 | 80 B | 0 B |
| 두 조회를 연속으로 실행 | **192 B** | **0 B** |

- Unity Editor 6000.3.13f1에서 Play Mode 진입 후 10초와 600프레임이 모두 지난 뒤 측정했습니다. 각 조건을 1,000회 예열하고 10,000회씩 5번 측정했습니다. 회차마다 실행 순서를 뒤집었습니다.
- `ProfilerRecorder`로 각 호출 전후의 `GC Allocated In Frame` 차이를 기록했습니다. 리스트 대여와 반환을 포함했고, 실제 특성 초기화와 레이어 변경은 제외했습니다.
- 기존처럼 스크립트를 두 번 조회하면 304 B였습니다. 중복 조회를 없애면서 112 B가 줄었고, 남은 두 조회에 리스트를 재사용하면서 192 B가 더 줄었습니다.
- 조회를 생략한 대조군은 0 B였습니다. 5회 모두 위 표와 같은 결과가 나왔습니다.

[회차별 할당량과 대조군 기록](../Data/listpool-lookups.csv)

</details>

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

| 스폰 1회 기준 | Before | After |
|---|---|---|
| 특성 초기화 | 조회 2회, 배열 2개 생성 | 조회 1회, `List<MonoBehaviour>` 재사용 |
| 레이어 지정 | 조회 1회, 배열 1개 생성 | 조회 1회, `List<Transform>` 재사용 |
| 두 작업에서 새로 만든 결과 배열 | **3개** | **0개** |

</details>

## 3. 이번 최적화의 의의

몬스터를 재사용해도 컴포넌트 목록을 받아 올 때마다 새 배열이 생겼습니다. 이 코드가 전투 중 얼마나 자주 실행되는지 보려고 일반 스테이지에서 한 웨이브에 가장 많은 몬스터가 등장하는 구간을 골랐습니다.

2-6 스테이지의 마지막 웨이브에서는 115마리가 80프레임 간격으로 나뉘어 등장합니다. **800프레임 중 몬스터가 등장한 프레임은 10개**였습니다. Unity Editor에서 같은 등장 간격으로 [개선 전(V1)과 후(V2)를 5회씩 측정](../Data/runs.csv)했습니다. 두 버전 모두 관리 메모리 할당은 있었지만, 측정 구간에 기록된 **가비지 컬렉션(GC) 횟수는 매번 0회**였습니다. 실제 플레이에서 끊김이 줄었는지는 확인하지 못했습니다.

이번에 배운 건 **한 번에 얼마나 할당하는지와 그 코드가 얼마나 자주 실행되는지를 함께 보는 법**입니다. 예를 들어 수백 개의 투사체가 매 프레임 충돌 대상을 찾을 때 같은 크기의 배열을 만든다면, 몬스터가 등장할 때만 만드는 경우보다 할당량이 훨씬 빠르게 쌓입니다. 앞으로 규모가 큰 프로젝트에서도 두 값을 직접 측정해 최적화할 순서를 정하겠습니다.

<details>
<summary>동작 검증 · 처음 스폰한 뒤에 추가된 특성도 초기화되는지 확인</summary>

최종 버전(V6)의 [PlayMode 테스트](../Data/playmode-v6.csv)에서 몬스터를 풀에 반납한 뒤 비활성 자식 오브젝트에 공격을 3번 막는 특성을 추가했습니다. 같은 오브젝트를 일반 몬스터로 다시 꺼내자 자식은 비활성 상태를 유지했고, **남은 방어 횟수는 3회에서 0회로 초기화됐습니다.**

</details>

<details>
<summary>단계별 측정 기록 · 컴포넌트 조회 개선 전후 (V1 → V2)</summary>

Unity Editor에서 몬스터 100마리를 유지하며 매 프레임 10마리씩 풀에 반환하고 다시 배치했습니다. 두 버전 모두 큐로 몬스터를 재사용했고, [같은 조건](Benchmark.md)에서 5회씩 측정해 회차별 평균의 중앙값을 비교했습니다.

| 반복 부하 테스트 | Before (V1) | After (V2) |
|---|---:|---:|
| 스폰 1회당 관리 메모리 할당량 | 1,786.16 B | 868.12 B |
| 반환과 스폰을 포함한 게임 루프의 프레임당 할당량 | 21,444.88 B | 12,264.89 B |

스폰당 할당량은 **918.04 B** 줄었습니다. V2에서는 중복 초기화를 없애고 결과 리스트를 재사용하면서, 보스 전용 콜라이더를 찾는 코드도 `TryGetComponent`로 바꿨습니다.

2번에서 조회만 따로 측정한 결과, 중복 조회 제거로 112 B, 리스트 재사용으로 192 B가 줄었습니다. V1에서 스폰을 1,200회 반복해 보니 콜라이더 조회와 상태 복원에 스폰당 약 620 B가 할당됐습니다. 이 구간에서 `TryGetComponent`만으로 얼마나 줄었는지는 따로 측정하지 않았습니다.

[Unity 문서](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/GameObject.TryGetComponent.html)에 따르면 `TryGetComponent`는 에디터에서 해당 컴포넌트가 없을 때 메모리를 할당하지 않습니다. 에디터에서 측정한 감소 폭은 모바일 빌드에서 달라질 수 있습니다.

[구간별 진단 기록](../Data/v1-diagnostic.csv) · [회차별 측정값](../Data/runs.csv) · [전체 최적화 과정 그래프](../Images/allocations.svg)

</details>

---

[개요](../README.md)　·　[오브젝트 풀링](ObjectPooling.md)　·　다음 [전체 결과와 검증 범위](Results.md)
