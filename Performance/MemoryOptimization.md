# Unity ListPool과 초기화 코드 개선으로 몬스터 재사용 시 메모리 할당 줄이기

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화

## 1. 왜 사용했는가?

전투 중 몬스터를 [오브젝트 풀](ObjectPooling.md)에서 꺼내 다시 배치할 때마다 약 1,786 B의 관리 메모리가 할당됐습니다. Unity Editor에서 스폰 과정을 1,200회 측정해 보니 큐에서 꺼내는 구간의 할당량은 합계 0 B였습니다. 비용이 큰 곳은 꺼낸 몬스터의 컴포넌트를 찾고 특성을 초기화하는 과정이었습니다.

전투 중에는 몬스터의 자식 오브젝트에 새 특성이 붙을 수 있습니다. 처음 찾은 컴포넌트 목록만 보관하면 이후에 추가한 특성은 초기화 대상에서 빠집니다. 그래서 **스폰할 때 필요한 컴포넌트를 한 번만 찾고, 검색 결과를 담는 리스트는 Unity의 `ListPool`로 재사용했습니다.**

## 2. 어떻게 구현했는가?

### 컴포넌트 검색과 특성 초기화

몬스터를 배치하는 코드와 몬스터 자체에서 각각 실행하던 특성 초기화를 한 곳으로 합쳤습니다. `GetComponentsInChildren`에 풀에서 빌린 리스트를 전달해 매번 새 배열을 만들던 비용을 줄였습니다. 비활성 자식까지 검색하고 초기화가 끝나면 리스트를 반환합니다.

레이어를 지정할 때도 리스트를 재사용했습니다. 보스 전용 콜라이더처럼 일반 몬스터에 없는 컴포넌트는 `TryGetComponent`로 찾아 존재할 때만 초기값을 복원합니다.

<details>
<summary>코드 보기 · 선택적 컴포넌트 조회와 검색 결과 리스트 재사용</summary>

기존 콜라이더 조회 방식입니다.

```csharp
spawnedMonster.GetComponent<MonsterColliderOverride>()?.RestoreDefaults();
```

변경한 코드입니다. 컴포넌트를 찾지 못할 때 발생하는 할당 비용은 에디터 환경에 따라 달라질 수 있습니다.

```csharp
if (spawnedMonster.TryGetComponent(out MonsterColliderOverride colliderOverride))
    colliderOverride.RestoreDefaults();
```

특성 초기화 시 `true`를 전달해 비활성 자식까지 포함합니다. `using` 범위를 벗어나면 리스트를 풀에 반환합니다.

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

### 같은 몬스터를 다시 쓸 때 초기화할 상태

검색 방식을 바꾼 뒤에도 스폰당 약 868 B가 할당됐습니다. 이후에는 상태이상, 웨이브 진행, 피격 판정, 렌더링 순서로 한 단계씩 변경했습니다. 진단용으로 넣은 계측 코드는 제거하고 매 단계마다 [같은 부하 테스트](Benchmark.md)를 5회씩 실행했습니다.

- **상태이상** · 스폰할 때마다 새로 만들던 규칙 객체 9개를 몬스터별로 보관하고 값을 덮어썼습니다. 한 몬스터의 면역 설정을 바꿔도 다른 몬스터에 영향을 주지 않습니다.
- **웨이브 진행** · 몬스터 사망 시 생존 수를 갱신하는 이벤트의 델리게이트를 한 번 만들어 구독과 해제에 재사용했습니다.
- **피격 판정** · 화면 밖에서 생성된 몬스터는 화면에 들어올 때까지 공격받지 않습니다. 이를 기다리던 코루틴을 없애고, 진입을 기다리는 동안에만 주기적으로 위치를 검사했습니다.
- **렌더링과 반환 처리** · 스프라이트 렌더러의 구성과 순서가 같으면 기존 배열을 유지했습니다. 풀로 돌려보낼 때 상태이상과 파티클을 정리하는 임시 컬렉션도 재사용했습니다.

<details>
<summary>상태이상 규칙 복사와 몬스터별 면역 설정 테스트</summary>

몬스터마다 기존 규칙 객체에 값을 복사합니다. 객체가 없거나 새 규칙이 더 필요할 때만 새 객체를 만들고, 복사 후 남은 항목을 제거합니다. 특성 목록 순회도 인덱스 방식으로 바꿨습니다.

```csharp
if (written == targetRules.Count)
    targetRules.Add(new MonsterStatusEffectRule(rule));
else if (targetRules[written] == null)
    targetRules[written] = new MonsterStatusEffectRule(rule);
else
    targetRules[written].CopyFrom(rule);
written++;
```

PlayMode 테스트에서는 같은 오브젝트를 화상 면역 몬스터, 일반 몬스터, 화상 면역 몬스터 순서로 재사용했습니다. 매번 설정에 맞게 화상 적용 여부가 바뀌고 옆의 일반 몬스터에는 계속 화상이 적용되는지 확인했습니다.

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

사망 이벤트 구독을 해제하고 다시 등록할 때마다 메서드를 델리게이트로 변환하던 부분을 바꿨습니다. 정적 메서드를 가리키는 델리게이트를 한 번 생성해 사용합니다.

```csharp
static readonly Action<Monster_Health> deathHandler = OnDied;
```

재사용할 몬스터가 이전 웨이브에 남아 있으면 해당 웨이브의 생존 수를 먼저 줄입니다. 몬스터 분열로 생긴 개체는 원래 웨이브에 포함합니다.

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

기존에는 `OnEnable`에서 대기 코루틴을 시작한 직후 몬스터 배치 코드가 다시 피격 판정을 준비해 코루틴과 대기 객체가 중복 생성될 수 있었습니다. 피격 판정을 먼저 준비하고 활성화 시점에 화면에 들어왔는지 확인하도록 바꿨습니다.

```csharp
ArmDamageVisibilityGate(spawnedMonster);
spawnedMonster.SetActive(true);
```

일시정지 중에는 게임 시간도 멈춰 다음 검사까지 남은 시간이 줄지 않습니다. 화면에 들어오면 피격을 허용하고 검사 컴포넌트를 끕니다.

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

몬스터를 재사용하거나 일시정지한 뒤 화면에 진입하는 경우를 테스트했습니다. 코루틴 재개와 `Update`의 실행 순서가 달라 화면 경계에서 피격을 허용하는 프레임은 달라질 수 있습니다.

</details>

<details>
<summary>렌더러 교체, 보스 이름 복원과 파티클 정리</summary>

렌더러 개수가 같아도 다른 렌더러로 교체될 수 있습니다. 목록을 비교해 참조와 순서가 같고 정렬 정보가 유효할 때만 기존 배열을 유지합니다.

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

보스로 사용한 오브젝트의 이름은 다음 스폰 때 원래대로 돌려놓습니다. 프리팹 참조가 바뀔 때만 이름을 읽어 저장합니다.

```csharp
if (nameSource != monsterPrefab)
{
    nameSource = monsterPrefab;
    pooledMonsterName = monsterPrefab.name;
}
spawnedMonster.name = pooledMonsterName;
```

몬스터를 반환할 때는 상태이상을 해제하고 파티클을 정리하는 과정에서 `HashSetPool`과 `ListPool`을 썼습니다. 이 작업은 주로 스폰 호출 바깥에서 일어납니다.

</details>

## 3. 어떤 결과를 얻었는가?

Unity Editor에서 몬스터 100마리 중 매 프레임 10마리를 한 마리씩 반환하고 다시 배치했습니다. **컴포넌트 조회와 특성 초기화를 함께 개선한 단계에서 스폰당 할당량이 1,786.16 B에서 868.12 B로 줄었습니다.** 이후 나머지 변경까지 적용한 결과는 스폰당 평균 0.12 B였습니다.

측정한 18,000프레임 중 17,979프레임에서 스폰 호출 10회의 합산 할당량이 0 B였습니다. 나머지 21프레임에서 발생한 할당도 포함해 평균을 냈습니다. 최초 생성이나 컴포넌트 구성이 바뀌는 경우에는 추가 할당이 발생할 수 있습니다.

### 단계별 측정값

그래프에서 V0는 순차 탐색, V1은 큐 도입 직후입니다. V2부터 V6까지는 아래 표의 변경을 차례로 적용했습니다. 스폰 호출 1회와 몬스터 반환까지 포함한 게임 루프 1프레임의 할당량을 각각 측정했습니다.

![V1부터 V6까지 초기화 단계를 바꿀 때마다 감소한 스폰당 및 루프 프레임당 할당량](../Images/allocations.svg)

| 단계 | 진단에서 할당이 관찰된 구간 | 정식 실험 B/스폰 | 직전 버전 대비 감소량 |
|---|---|---:|---:|
| V1 | 큐에서 대여할 때 0 B | 1,786.16 | — |
| V2 | 선택적 콜라이더 조회 약 620 B, 레이어와 특성 초기화 약 305 B | 868.12 | **918.04 B** |
| V3 | 상태이상 규칙 약 361 B, 특성 순회 약 40 B | 468.13 | 399.99 B |
| V4 | 웨이브 등록 약 259 B | 212.13 | 256.00 B |
| V5 | 피격 가능 시점 판정 약 140 B | 76.12 | 136.01 B |
| V6 | 프리팹 이름 약 36 B, 렌더러 정렬 약 45 B | **0.12** | 76.00 B |

표의 감소량은 해당 단계에서 함께 변경한 코드 전체의 효과입니다. 예를 들어 V2의 918.04 B에는 리스트 재사용, 중복 초기화 제거, 콜라이더 조회 방식 변경이 모두 포함됩니다.

[진단 표본](../Data/v1-diagnostic.csv)에서는 스폰당 1,832.20 B가 기록됐습니다. 예열 길이와 계측 코드가 달라 정식 실험의 1,786.16 B와 차이가 있습니다.

큐 도입 직후와 최종 버전을 비교하면 스폰당 평균 할당량은 99.99% 줄었습니다. 마지막 단계에서 스폰당 할당량은 76.00 B, 반환까지 포함한 루프의 할당량은 프레임당 약 1,960 B 줄었습니다.

---

[개요](../README.md)　·　[오브젝트 풀링](ObjectPooling.md)　·　다음 [전체 결과와 검증 범위](Results.md)
