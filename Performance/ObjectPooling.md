# 02　Queue 기반 몬스터 오브젝트 풀링

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화　/　V0 → V1

## 1. 왜 사용했는가?

초기 버전 V0는 풀에서 몬스터를 다시 꺼낼 때마다 부모 오브젝트의 첫 번째 자식부터 비활성 몬스터를 찾았습니다. Unity Editor에서 몬스터 100마리를 순서대로 재사용하자 마지막 10마리의 평균 스폰 시간이 첫 10마리보다 **7.03 µs** 길었습니다.

몬스터가 비활성화되는 시점에는 어떤 인스턴스를 다시 쓸 수 있는지 이미 알 수 있습니다. 이때 인스턴스를 **큐에 등록하고 다음 스폰 때 반환 순서대로 꺼내도록** 바꿨습니다.

## 2. 어떻게 구현했는가?

### V0　목록의 뒤쪽일수록 느려지는 원인 확인

**`MonsterSpawner.cs` · V0**

```csharp
private GameObject GetOrCreateMonsterInstance(Transform parent)
{
    for (int index = 0; index < parent.childCount; index++)
    {
        Transform child = parent.GetChild(index);
        if (child != null
            && !child.gameObject.activeSelf
            && child.GetComponentInChildren<Monster_Health>(true) != null)
        {
            return child.gameObject;
        }
    }

    return Instantiate(monsterPrefab, parent);
}
```

한 마리를 끄고 곧바로 다시 꺼내는 실험에서는 재사용 가능한 몬스터가 매번 한 마리입니다. 순회 순서로 계산하면 1~10번째 슬롯에서는 평균 5.5개, 91~100번째 슬롯에서는 평균 95.5개의 자식을 확인합니다.

### V1　몬스터가 실제로 비활성화될 때 반환

사망 이벤트가 발생한 뒤에도 경험치 지급과 사망 이펙트 처리가 이어집니다. 웨이브를 초기화할 때는 죽지 않은 몬스터도 한꺼번에 꺼집니다. 두 경우를 모두 처리하기 위해 **실제로 비활성화될 때** 반환을 요청하도록 했습니다.

**`Monster_Health.cs` · V1**

```csharp
private void OnDisable()
{
    StopBurn();
    StopPoison();
    if (PoolOwner != null)
        PoolOwner.OnMonsterDisabled(this);
}
```

부모가 꺼지면 자식의 `OnDisable`도 실행될 수 있습니다. 자식의 `activeSelf`가 여전히 참이면 활성 상태를 유지해야 하는 몬스터이므로 큐에 넣지 않습니다. 부모가 꺼진 동안 놓친 반환은 이후 필요할 때 자식 목록을 다시 확인해 복구합니다.

**`MonsterSpawner.cs` · V1에서 반환을 등록하는 코드**

```csharp
internal void OnMonsterDisabled(Monster_Health health)
{
    GameObject instance = health.PoolInstance;
    if (instance == null || indexedRoot == null || instance.transform.parent != indexedRoot)
        return;

    if (instance.activeSelf)
    {
        // A parent was disabled. Children may now change state without callbacks.
        if (!instance.activeInHierarchy)
            checkForMissedReturns = true;
        return;
    }

    // A direct SetActive(true/false) cycle must invalidate the older FIFO slot.
    available.Enqueue((health, ++health.PoolReturnId));
}
```

### 중복 반환과 외부 활성화 처리

외부 코드가 이미 반환한 몬스터를 직접 켰다가 다시 끄면 큐에 같은 인스턴스가 두 번 들어갈 수 있습니다. 매번 큐 중간을 검색해 이전 항목을 지우면 순차 탐색 비용이 다시 생깁니다.

반환할 때마다 `PoolReturnId`를 올리고 그 시점의 번호를 큐에 함께 넣었습니다. 꺼낼 때 번호가 다르면 오래된 항목입니다. 파괴됐거나 다른 풀로 옮겨진 인스턴스도 건너뜁니다.

**`MonsterSpawner.cs` · V1에서 재사용 대상을 찾는 코드**

```csharp
private bool TryRent(Transform parent, out GameObject instance)
{
    while (available.Count > 0)
    {
        var (health, returnId) = available.Dequeue();
        if (health == null || health.PoolOwner != this || health.PoolReturnId != returnId)
            continue;

        instance = health.PoolInstance;
        if (instance != null && !instance.activeSelf && instance.transform.parent == parent)
            return true;
    }

    instance = null;
    return false;
}
```

정상적인 재사용 경로에서 **인스턴스를 찾는 비용은 O(n)에서 평균 O(1)**로 줄었습니다. 오래된 항목이 여러 개면 한 번에 여러 항목을 버릴 수 있습니다. 최초 등록과 누락 복구, 풀 고갈 시 새 인스턴스 생성, 스폰 초기화 비용은 별개입니다.

<details>
<summary>PlayMode 테스트 · A 반환 → 외부에서 A 활성화 → B 반환 → A 재반환</summary>

오래된 A 항목을 건너뛰고 B, A 순서로 한 번씩 나오는지 확인했습니다.

**`MonsterSpawnerPoolPlayModeTests.cs` · V1**

```csharp
[Test]
public void ExternalActivationAndReturnInvalidateEarlierQueueSlot()
{
    var first = Spawn();
    var second = Spawn();
    first.SetActive(false);
    first.SetActive(true);
    second.SetActive(false);
    first.SetActive(false);
    Assert.That(Spawn(), Is.SameAs(second));
    Assert.That(Spawn(), Is.SameAs(first));
    Assert.That(Alive, Is.EqualTo(2));
}
```

</details>

### 일괄 반환 때 추가로 발생한 4,224 B 추적

처음에는 큐가 필요할 때마다 커지도록 뒀습니다. 2-6 스테이지에서 예열한 115마리를 한 번에 반환하는 프레임에 추가 할당이 나타났습니다.

| 구현 | 첫 프레임 루프 할당량 | 그중 스폰 12회 할당량 |
|---|---:|---:|
| V0 순차 탐색 | 84,744 B | 21,576 B |
| 초기 큐 구현 | 88,968 B | 21,576 B |
| V1 초기 용량 128칸 | 84,744 B | 21,576 B |

스폰 호출 자체의 수치가 같아서 반환 과정의 큐 확장에 주목했습니다. 일반 스테이지 45개의 웨이브 900개를 조사한 결과 한 웨이브의 최대 등장 수는 115마리였습니다. 큐 생성 시 참조와 반환 번호를 담을 공간 128칸을 확보했습니다.

**`MonsterSpawner.cs` · V1**

```csharp
private const int InitialPoolCapacity = 128;
private readonly Queue<(Monster_Health health, int returnId)> available = new(InitialPoolCapacity);
```

초기 배열의 할당 시점은 예열 전으로 옮겼습니다. 몬스터는 필요할 때 생성하며, 분열 등으로 반환 수가 128개를 넘으면 큐가 커집니다. [첫 프레임 5회 측정값](../Data/first-return.csv)

## 3. 어떤 결과를 얻었는가?

Unity Editor에서 몬스터 100마리 중 매 프레임 10마리씩 재사용했습니다. 첫 10마리와 마지막 10마리의 평균 스폰 시간 차이는 **7.03 µs에서 0.35 µs로 감소**했습니다. 그래프에는 검색과 초기화, 활성화까지 포함한 스폰 호출 전체의 실측값을 표시했습니다.

![재사용 순서 10구간별 평균 스폰 시간. V0는 뒤쪽일수록 길어지고 V1은 약 41마이크로초로 유지된다.](../Images/spawn-order.svg)

Unity Editor · 100마리 중 매 프레임 10마리 재사용 · [구간별 수치](../Data/spawn-order.csv) · [측정 방법](Benchmark.md)

| Spawn 시나리오 | V0 | V1 |
|---|---:|---:|
| 평균 스폰 시간 | 44.98 µs | **41.31 µs** |
| 반환 포함 루프 평균 | 1.152 ms | 1.116 ms |
| 스폰당 할당량 | 1,786.15 B | **1,786.16 B** |

스폰 시간은 **8.2% 단축**됐지만 할당량은 거의 같았습니다. 다음 실험에서는 큐에서 꺼낸 뒤 실행하는 코드를 구간별로 나눠 측정했습니다.

<details>
<summary>그래프 집계 방식</summary>

예열 600프레임과 측정 3,600프레임은 모두 순환 주기인 10프레임의 배수입니다. 측정 프레임의 0부터 시작하는 인덱스를 10으로 나눈 나머지로 묶었습니다. 각 구간에서 회차당 360프레임, 3,600회의 평균 스폰 시간을 계산하고 5회 중앙값을 사용했습니다.

</details>

---

[개요](../README.md)　·　[01　벤치마크](Benchmark.md)　·　다음 [03　스폰당 1,786 B의 원인](MemoryOptimization.md)
