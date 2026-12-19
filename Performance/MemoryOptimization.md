# ListPool과 초기화 개선으로 몬스터 재사용 시 메모리 할당 줄이기

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화

## 1. 문제 원인

[오브젝트 풀](ObjectPooling.md)을 큐 기반으로 바꾼 뒤에도 Unity Editor의 반복 부하 테스트에서 스폰 한 번에 평균 약 1,786 B의 관리 메모리가 할당됐습니다. 이 수치만으로는 전투 중 부담이 얼마나 될지 판단하기 어려워, 실제 스테이지의 몬스터 등장 간격을 재현해 프레임별 할당량도 확인했습니다.

2-6 스테이지의 마지막 웨이브에서 몬스터가 등장한 프레임은 800프레임 중 10개였습니다. 한 번에 11~12마리가 등장해 **해당 프레임의 스폰에만 약 20 KB가 할당됐습니다.** 이 웨이브에서 GC는 관측되지 않았습니다.

스폰을 1,200회 반복하며 구간별로 측정해 보니 컴포넌트 조회와 특성 초기화 과정에서 가장 많은 메모리가 할당됐습니다. 코드를 확인하니 같은 특성을 두 번 초기화하고, 조회 결과를 담는 배열도 매번 새로 만들고 있었습니다. 전투 동작을 그대로 유지하면서 줄일 수 있는 비용이라 이 부분부터 손봤습니다.

처음 조회한 컴포넌트 목록을 계속 쓰면 전투 중에 자식 오브젝트에 새로 붙은 특성이 초기화에서 빠집니다. 그래서 **스폰할 때마다 필요한 컴포넌트를 한 번씩 조회하되, 결과를 담는 리스트는 Unity의 `ListPool`로 재사용했습니다.**

## 2. 단계별 개선

### 컴포넌트 조회와 중복 초기화 정리 (V2)

몬스터를 배치하는 코드와 몬스터 내부에서 각각 실행하던 특성 초기화를 한 곳으로 합쳤습니다. `GetComponentsInChildren`에 `ListPool`에서 빌린 리스트를 넘기고, 비활성 자식 오브젝트의 특성까지 초기화한 뒤 리스트를 풀에 반환했습니다.

레이어를 지정할 때도 같은 방식으로 리스트를 재사용했습니다. 보스 전용 콜라이더처럼 일부 몬스터에만 있는 컴포넌트는 `TryGetComponent`로 조회해 찾았을 때만 초기값을 복원했습니다.

<details>
<summary>코드 보기 · 선택적 컴포넌트 조회와 검색 결과 리스트 재사용</summary>

기존에는 `GetComponent`로 보스 전용 콜라이더를 찾은 뒤 초기값을 복원했습니다.

```csharp
spawnedMonster.GetComponent<MonsterColliderOverride>()?.RestoreDefaults();
```

`TryGetComponent`를 사용하면 조회 결과로 콜라이더가 있는지 바로 확인할 수 있습니다. 콜라이더를 찾지 못했을 때 발생하는 할당량은 에디터 환경에 따라 달라질 수 있습니다.

```csharp
if (spawnedMonster.TryGetComponent(out MonsterColliderOverride colliderOverride))
    colliderOverride.RestoreDefaults();
```

`GetComponentsInChildren`의 첫 번째 인수에 `true`를 전달해 비활성 자식 오브젝트도 검색에 포함했습니다. 초기화를 마치고 `using` 범위를 벗어나면 리스트는 자동으로 풀에 반환됩니다.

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

</details>

### 초기화 과정에 남은 메모리 할당 줄이기 (V3~V6)

컴포넌트 조회 방식을 바꾼 뒤에도 스폰 한 번에 약 868 B가 할당됐습니다. 구간별 측정 결과를 바탕으로 상태이상, 웨이브 진행, 피격 판정, 렌더링과 반환 처리를 차례로 개선했습니다. 단계별로 효과를 비교하기 위해 진단용 계측 코드를 제거한 뒤, 변경할 때마다 [같은 부하 테스트](Benchmark.md)를 5회씩 실행했습니다.

- **상태이상 (V3)** · 스폰할 때마다 새로 만들던 상태이상 규칙 객체 9개를 몬스터별로 보관하고, 재사용할 때는 값만 덮어썼습니다. 각 몬스터가 별도의 규칙 객체를 갖기 때문에 한 마리의 면역 설정을 바꿔도 다른 몬스터에는 영향을 주지 않습니다.
- **웨이브 진행 (V4)** · 몬스터 사망 이벤트를 구독하거나 해제할 때마다 새 델리게이트가 생성되고 있었습니다. 생존 수를 갱신하는 정적 메서드의 델리게이트를 한 번만 만들어 구독과 해제에 재사용했습니다.
- **피격 판정 (V5)** · 화면 밖에서 스폰된 몬스터는 화면에 들어올 때까지 공격을 받지 않아야 합니다. 화면 진입을 기다리던 코루틴을 없애고, 대기 중에만 `Update`에서 주기적으로 위치를 확인했습니다. 몬스터가 화면에 들어오면 피격을 허용하고 검사 컴포넌트를 껐습니다.
- **렌더링과 반환 처리 (V6)** · 스프라이트 렌더러의 참조와 순서가 같고 정렬 정보가 유효하면 기존 배열을 그대로 사용했습니다. 몬스터를 반환할 때 상태이상과 파티클을 정리하는 데 쓰는 임시 컬렉션도 풀에서 빌려 썼습니다.

<details>
<summary>상태이상 규칙 복사와 몬스터별 면역 설정 테스트</summary>

몬스터마다 보관해 둔 규칙 객체에 새 설정값을 복사합니다. 객체가 없거나 규칙 수가 늘어났을 때만 새 객체를 만들고, 복사를 마친 뒤 남은 항목은 제거합니다. 특성 목록은 인덱스로 순회하도록 바꿨습니다.

```csharp
if (written == targetRules.Count)
    targetRules.Add(new MonsterStatusEffectRule(rule));
else if (targetRules[written] == null)
    targetRules[written] = new MonsterStatusEffectRule(rule);
else
    targetRules[written].CopyFrom(rule);
written++;
```

PlayMode 테스트에서는 같은 오브젝트를 화상 면역 몬스터, 일반 몬스터, 다시 화상 면역 몬스터 순으로 재사용했습니다. 매번 설정에 따라 화상 적용 여부가 바뀌는지, 옆에 있는 일반 몬스터에는 계속 화상이 적용되는지 확인했습니다.

```csharp
var shielded = Spawn(armored);
var other = Spawn(normal);
Assert.That(AcceptsBurn(shielded), Is.False);
Assert.That(AcceptsBurn(other), Is.True);
shielded.SetActive(false);
Assert.That(Spawn(normal), Is.SameAs(shielded));
Assert.That(AcceptsBurn(shielded), Is.True);
shielded.SetActive(false);
Assert.That(Spawn(armored), Is.SameAs(shielded));
Assert.That(AcceptsBurn(shielded), Is.False);
Assert.That(AcceptsBurn(other), Is.True);
```

</details>

<details>
<summary>사망 이벤트를 다시 연결할 때 웨이브별 생존 수 유지</summary>

기존에는 사망 이벤트를 해제하고 다시 연결할 때마다 같은 메서드를 델리게이트로 변환했습니다. 이 델리게이트를 정적 필드에 저장해 두고 구독과 해제에 함께 사용했습니다.

```csharp
static readonly Action<Monster_Health> deathHandler = OnDied;
```

재사용할 몬스터가 이전 웨이브의 생존 목록에 남아 있으면 그 웨이브의 생존 수를 먼저 줄입니다. 몬스터가 분열해 생긴 개체는 원래 몬스터와 같은 웨이브에 등록합니다.

```csharp
if (living.TryGetValue(monster, out int previous)) Decrement(previous);
monster.Died -= deathHandler;
int wave = inheritedWave > 0 ? inheritedWave : Math.Max(1, currentWave);
living[monster] = wave;
counts.TryGetValue(wave, out int count);
counts[wave] = count + 1;
monster.Died += deathHandler;
```

</details>

<details>
<summary>화면 진입 전 피격을 막고 일시정지 중 검사 간격 유지</summary>

기존에는 `OnEnable`에서 대기 코루틴을 시작한 직후 스폰 코드가 피격 판정을 다시 준비했습니다. 이때 코루틴과 대기 객체가 중복으로 생성될 수 있었습니다. 피격 판정을 먼저 준비한 뒤 오브젝트를 켜고, `OnEnable`에서 화면 진입 여부를 확인하도록 순서를 바꿨습니다.

```csharp
ArmDamageVisibilityGate(spawnedMonster);
spawnedMonster.SetActive(true);
```

게임 시간을 기준으로 위치를 검사하므로 일시정지 중에는 다음 검사까지 남은 시간이 줄어들지 않습니다. 몬스터가 화면에 들어오면 피격을 허용하고 검사 컴포넌트를 끕니다.

```csharp
private void Update()
{
    if (Time.timeAsDouble >= nextCheckTime)
        CheckVisibility();
}

private void CheckVisibility()
{
    if (!IsVisibleEnough())
    {
        nextCheckTime = Time.timeAsDouble + Mathf.Max(0.01f, checkInterval);
        return;
    }

    monsterHealth?.SetDamageable(true);
    enabled = false;
}
```

몬스터를 재사용하거나 일시정지를 해제한 뒤 화면에 진입하는 경우를 테스트했습니다. 코루틴의 재개 시점과 `Update`의 실행 시점이 달라 화면 경계에서 피격을 허용하는 프레임은 이전과 달라질 수 있습니다.

</details>

<details>
<summary>렌더러 교체, 보스 이름 복원과 파티클 정리</summary>

렌더러 수가 같아도 일부가 다른 렌더러로 교체됐을 수 있습니다. 그래서 참조와 순서를 하나씩 비교하고, 모두 일치하면서 기존 정렬 정보도 유효할 때만 배열을 재사용했습니다.

```csharp
using var lease = ListPool<SpriteRenderer>.Get(out var cachedRenderers);
GetComponentsInChildren(true, cachedRenderers);
if (cachedRenderers.Count == 0)
{
    spriteRenderers = System.Array.Empty<SpriteRenderer>();
    relativeSortingOrders = null;
    return;
}

if (IsSameRendererSet(cachedRenderers) && relativeSortingOrders != null)
{
    return;
}

spriteRenderers = cachedRenderers.ToArray();
```

보스로 사용한 오브젝트는 다음 스폰 때 원래 이름으로 되돌립니다. 프리팹의 이름을 저장해 두고 프리팹 참조가 바뀔 때만 다시 읽도록 했습니다.

```csharp
if (nameSource != monsterPrefab)
{
    nameSource = monsterPrefab;
    pooledMonsterName = monsterPrefab.name;
}
spawnedMonster.name = pooledMonsterName;
```

몬스터를 풀에 반환할 때 상태이상을 해제하고 파티클을 정리하는 과정에도 `HashSetPool`과 `ListPool`을 사용했습니다. 이 작업은 주로 스폰 호출 구간 밖에서 이뤄집니다.

</details>

## 3. 측정 결과

Unity Editor에서 큐 도입 직후(V1)와 최종 버전(V6)을 두 조건으로 나눠 비교했습니다. 조건별로 5회씩 측정했습니다. 할당량과 처리 시간은 [회차별 평균](../Data/runs.csv)의 중앙값을, GC 횟수는 5회 합계를 사용했습니다.

**반복 부하 테스트**에서는 몬스터 100마리를 배치한 뒤, 한 마리를 풀에 반환하고 다시 배치하는 작업을 매 프레임 10회씩 반복했습니다. 스폰당 할당량은 1,786.16 B에서 0.12 B로 99.99% 줄었고, 측정 중 기록된 GC 횟수는 V1에서 3회, V6에서 0회였습니다.

V6에서 측정한 18,000프레임 중 17,979프레임에서는 스폰 10회의 합산 할당량이 0 B였습니다. 나머지 21프레임의 할당량도 회차별 평균에 포함했습니다. 몬스터를 처음 생성하거나 컴포넌트 구성이 바뀔 때는 추가 할당이 발생할 수 있습니다.

**2-6 스테이지의 등장 간격을 재현한 테스트**에서는 몬스터 115마리를 80프레임 간격으로 10번에 나눠 등장시켰습니다. 공격과 승패 처리는 제외했습니다. GC는 두 버전 모두 0회였습니다. 게임 루프의 평균 처리 시간은 V1에서 0.421 ms, V6에서 0.413 ms로 차이가 0.01 ms 미만이었습니다.

반복 스폰에 따른 메모리 할당은 크게 줄었지만, **실제 웨이브 간격에서는 평균 처리 시간의 차이가 작았습니다.** 모바일에서 끊김이 줄었는지는 이 결과만으로 알 수 없습니다. 추가 최적화가 필요한지 판단하려면 실기기에서 몬스터가 몰릴 때 프레임이 지연되는지, 그때 스폰과 GC에 각각 얼마나 시간이 걸리는지 확인해야 합니다.

### 단계별 측정값

그래프에서 V0는 순차 탐색을 사용한 버전이고 V1은 큐를 도입한 버전입니다. V2부터 V6까지는 앞에서 설명한 변경 사항을 차례로 적용했습니다. 각 단계에서 스폰 1회당 할당량과 몬스터 반환까지 포함한 게임 루프의 프레임당 할당량을 함께 기록했습니다.

![V1부터 V6까지 초기화 단계를 바꿀 때마다 감소한 스폰당 및 루프 프레임당 할당량](../Images/allocations.svg)

| 단계 | 진단에서 할당이 관찰된 구간 | 정식 실험 B/스폰 | 직전 버전 대비 감소량 |
|---|---|---:|---:|
| V1 | 큐에서 대여할 때 0 B | 1,786.16 | — |
| V2 | 선택적 콜라이더 조회 약 620 B, 레이어와 특성 초기화 약 305 B | 868.12 | **918.04 B** |
| V3 | 상태이상 규칙 약 361 B, 특성 순회 약 40 B | 468.13 | 399.99 B |
| V4 | 웨이브 등록 약 259 B | 212.13 | 256.00 B |
| V5 | 피격 가능 시점 판정 약 140 B | 76.12 | 136.01 B |
| V6 | 프리팹 이름 약 36 B, 렌더러 정렬 약 45 B | **0.12** | 76.00 B |

표의 감소량은 각 단계에서 함께 수정한 코드 전체의 효과입니다. 예를 들어 V2에서 줄어든 918.04 B에는 리스트 재사용, 중복 초기화 제거, 콜라이더 조회 방식 변경의 효과가 모두 포함돼 있습니다.

[진단 표본](../Data/v1-diagnostic.csv)에서는 스폰당 1,832.20 B, 정식 실험에서는 1,786.16 B가 측정됐습니다. 진단할 때는 예열 시간이 짧고 구간별 계측 코드도 포함돼 있어 두 측정값에 차이가 있습니다.

마지막 단계인 V6에서 스폰당 할당량은 V5보다 76.00 B 줄었습니다. 몬스터를 반환할 때 임시 컬렉션을 재사용한 효과까지 포함하면 게임 루프의 프레임당 할당량은 약 1,960 B 줄었습니다.

---

[개요](../README.md)　·　[오브젝트 풀링](ObjectPooling.md)　·　다음 [전체 결과와 검증 범위](Results.md)
