# 03　ListPool과 초기화 로직 개선으로 몬스터 스폰 시 할당량 줄이기

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화　/　V1 → V6

## 1. 왜 사용했는가?

[큐를 도입한 V1](ObjectPooling.md)에서도 몬스터 한 마리를 다시 꺼내 전투에 배치할 때마다 약 1,786 B가 할당됐습니다. 그중 **큐에서 꺼내는 구간은 1,200회 합계 0 B**였습니다. 원인을 찾기 위해 몬스터가 전투에 다시 참여할 때까지 초기화 단계별 할당량을 측정했습니다.

가장 먼저 눈에 띈 곳은 컴포넌트 탐색과 특성 초기화였습니다. 전투 중에 자식 컴포넌트가 추가될 수 있어 검색 결과를 고정하면 새 특성을 놓칩니다. 그래서 **필요한 검색은 한 번만 수행하고, 결과를 담는 목록은 Unity의 `ListPool`에서 빌려 쓰는 방식**을 선택했습니다.

## 2. 어떻게 구현했는가?

### 진단과 버전별 비교를 분리

V1 코드의 주요 호출 전후에 Unity의 할당량 카운터를 읽는 코드를 넣어 1,200회 진단했습니다. 그 결과를 바탕으로 변경 순서를 정했습니다. 각 단계를 적용한 뒤에는 진단 코드를 빼고 [같은 벤치마크](Benchmark.md)를 5회씩 실행했습니다.

### V2　중복 탐색을 없애고 검색 결과를 담는 목록 재사용

스폰할 때마다 일반 몬스터에 없는 보스용 콜라이더까지 조회하고 있었습니다. `TryGetComponent`로 조회해 해당 컴포넌트가 있을 때만 기본값을 복원했습니다. 컴포넌트를 찾지 못할 때의 할당 비용은 에디터 환경에 따라 달라질 수 있습니다.

**`MonsterSpawner.cs` · V1**

```csharp
spawnedMonster.GetComponent<MonsterColliderOverride>()?.RestoreDefaults();
```

**같은 위치의 V2 코드**

```csharp
if (spawnedMonster.TryGetComponent(out MonsterColliderOverride colliderOverride))
    colliderOverride.RestoreDefaults();
```

스포너와 `MonsterRuntime`에서 각각 하던 특성 초기화도 한 곳으로 합쳤습니다. 첫 스폰 이후에 추가된 비활성 자식까지 포함하려고 `GetComponentsInChildren`에 `true`와 재사용할 리스트를 전달했습니다. 레이어를 지정할 때도 같은 방식을 적용했습니다.

**`MonsterRuntime.cs` · V2**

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

### V3　서로 다른 몬스터의 화상 면역이 섞이지 않게 하기

기존에는 스폰할 때마다 대상 목록을 비우고 상태이상 규칙 9개를 다시 생성했습니다. 원본 규칙을 여러 몬스터가 공유하면 한 인스턴스에서 수정한 면역 설정이 다른 몬스터의 판정에 영향을 줄 수 있습니다.

**몬스터마다 규칙 객체를 보관**하고 재사용 시 각 객체에 값을 덮어썼습니다. 슬롯이 부족할 때만 새 객체를 만들고, 복사 후 남은 항목은 제거합니다. 특성 목록 순회도 인덱스 방식으로 변경했습니다.

**`MonsterStatusEffectProfile.cs` · V3의 `CopyRules` 반복문 내부**

```csharp
if (written == targetRules.Count)
    targetRules.Add(new MonsterStatusEffectRule(rule));
else if (targetRules[written] == null)
    targetRules[written] = new MonsterStatusEffectRule(rule);
else
    targetRules[written].CopyFrom(rule);
written++;
```

<details>
<summary>PlayMode 테스트 · 화상 면역 몬스터를 일반 몬스터로 재사용했다가 다시 면역 몬스터로 전환</summary>

동일한 인스턴스가 교체될 때마다 화상 적용 여부가 바뀌고, 옆의 일반 몬스터는 계속 화상을 받는지 검사했습니다.

**`MonsterSpawnOptimizationPlayModeTests.cs` · V6**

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

### V4　웨이브별 생존 수를 유지하면서 이벤트 등록 비용 줄이기

같은 인스턴스를 다른 웨이브에 등록할 때는 이전 웨이브의 생존 수를 줄이고 사망 이벤트 구독을 갱신해야 합니다. 기존에는 구독 해제와 재등록 시점마다 `OnDied` 메서드를 델리게이트로 변환했습니다.

정적 메서드를 가리키는 델리게이트를 한 번 생성해 두 곳에서 재사용했습니다. 기존 구독을 해제하는 순서와 분열로 생긴 몬스터가 원래 웨이브에 귀속되는 처리도 유지했습니다.

**`BattleWaveProgress.cs` · V4의 필드와 `RecordSpawn` 본문 일부**

```csharp
static readonly Action<Monster_Health> deathHandler = OnDied;
```

```csharp
if (living.TryGetValue(monster, out int previous)) Decrement(previous);
monster.Died -= deathHandler;
int wave = inheritedWave > 0 ? inheritedWave : Math.Max(1, currentWave);
living[monster] = wave;
counts.TryGetValue(wave, out int count);
counts[wave] = count + 1;
monster.Died += deathHandler;
```

### V5　대기 코루틴을 없애고 화면 진입 시점에 피격 허용

몬스터가 화면 밖에서 생성되면 안으로 들어올 때까지 피해를 받지 않아야 합니다. 기존에는 `OnEnable`에서 대기 코루틴을 시작한 직후 스포너가 다시 판정을 준비하면서 코루틴과 대기 객체가 중복 생성될 수 있었습니다.

활성화 전에 판정을 준비하고, 활성화 시 즉시 화면 진입 여부를 확인했습니다. 대기 중에만 게임 시간을 기준으로 재검사합니다. 화면에 들어오면 피격을 허용하고 판정 컴포넌트를 끕니다.

**`MonsterSpawner.cs` · V5의 활성화 순서**

```csharp
ArmDamageVisibilityGate(spawnedMonster);
spawnedMonster.SetActive(true);
```

**`MonsterDamageVisibilityGate.cs` · V5**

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

일시정지 중에는 게임 시간도 멈춰 다음 검사 시점까지 남은 시간이 줄지 않습니다. 몬스터 재사용과 일시정지 후 화면 진입 동작을 테스트했습니다. 코루틴 재개와 `Update`의 실행 순서가 달라 경계를 통과하는 정확한 판정 프레임은 달라질 수 있습니다.

### V6　렌더러 교체와 보스 이름 복구 처리하기

스프라이트가 교체되면 그리기 순서를 다시 계산해야 합니다. 렌더러 개수가 같아도 실제 객체가 바뀔 수 있어 목록의 참조와 순서를 비교했습니다. 구성이 같고 정렬 정보가 유효하면 기존 배열을 계속 씁니다.

**`MonsterSortingOrder.cs` · V6의 `CacheSpriteRenderers` 일부**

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

보스로 사용한 몬스터는 이름이 바뀔 수도 있습니다. 프리팹 참조가 바뀔 때 이름을 읽어 보관하고, 재사용할 때마다 이 값으로 복구합니다.

**`MonsterSpawner.cs` · V6**

```csharp
if (nameSource != monsterPrefab)
{
    nameSource = monsterPrefab;
    pooledMonsterName = monsterPrefab.name;
}
spawnedMonster.name = pooledMonsterName;
```

반환 시점에 상태이상을 해제하고 파티클을 정리할 때도 `HashSetPool`과 `ListPool`을 적용했습니다. 이 작업은 주로 스폰 호출 바깥에서 일어납니다.

## 3. 어떤 결과를 얻었는가?

Unity Editor에서 100마리 중 매 프레임 10마리를 재사용했습니다. V1에서 V2로 바꾸자 스폰당 할당량이 **1,786.16 B에서 868.12 B로 918.04 B 감소**했습니다. V6까지 모든 개선을 누적한 결과는 **스폰당 평균 0.12 B**로 V1 대비 99.99% 줄었습니다.

![V1부터 V6까지 초기화 단계를 바꿀 때마다 감소한 스폰당 및 루프 프레임당 할당량](../Images/allocations.svg)

### 각 변경 단계에서 줄어든 할당량

| 단계 | 진단에서 할당이 관찰된 구간 | 정식 실험 B/스폰 | 직전 버전 대비 감소량 |
|---|---|---:|---:|
| V1 | 큐에서 대여할 때 0 B | 1,786.16 | — |
| V2 | 선택적 콜라이더 조회 약 620 B, 레이어와 특성 초기화 약 305 B | 868.12 | **918.04 B** |
| V3 | 상태이상 규칙 약 361 B, 특성 순회 약 40 B | 468.13 | 399.99 B |
| V4 | 웨이브 등록 약 259 B | 212.13 | 256.00 B |
| V5 | 피격 가능 시점 판정 약 140 B | 76.12 | 136.01 B |
| V6 | 프리팹 이름 약 36 B, 렌더러 정렬 약 45 B | **0.12** | 76.00 B |

[진단 표본](../Data/v1-diagnostic.csv)의 전체 구간 합계는 스폰당 1,832.20 B입니다. 예열 길이와 계측 코드가 달라 정식 실험의 1,786.16 B와 차이가 있습니다. 표의 감소량은 각 버전에서 함께 바꾼 코드 전체의 효과입니다.

V5에서 V6로 바꿀 때 **스폰당 할당량은 76.00 B**, 반환을 포함한 **루프 할당량은 프레임당 약 1,960 B** 줄었습니다.

### 0.12 B의 의미

V6에서 10회 스폰을 합산한 할당량이 0 B인 프레임은 18,000개 중 17,979개였습니다. 나머지 21개에서는 할당이 관측됐습니다. **0.12 B는 여러 호출을 평균한 값**이며, 최초 생성이나 구성이 바뀌는 모든 경우에 무할당을 보장하지는 않습니다.

---

[개요](../README.md)　·　[02　오브젝트 풀링](ObjectPooling.md)　·　다음 [04　전체 결과와 검증 범위](Results.md)
