# Queue 기반 몬스터 오브젝트 풀링

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화

## 1. 왜 사용했는가?

몬스터가 몰려오는 웨이브마다 오브젝트를 새로 생성하는 비용을 줄이려고, 처치한 몬스터를 비활성화해 다음 스폰에 재사용했습니다. 처음에는 스폰할 때마다 풀의 첫 번째 자식부터 순서대로 비활성 오브젝트를 찾았습니다.

목록에 있는 100마리 중 마지막 한 마리만 비활성 상태라면 몬스터 하나를 꺼내기 위해 100마리를 전부 확인해야 합니다. 이미 비활성화할 때 어떤 몬스터를 다시 쓸 수 있는지 알 수 있으므로, **반환한 몬스터를 큐에 넣고 다음 스폰 때 앞에서 하나씩 꺼내도록** 바꿨습니다.

## 2. 어떻게 구현했는가?

사망 직후에는 경험치 지급과 사망 이펙트 처리가 남아 있고, 웨이브 초기화 때는 살아 있는 몬스터도 한꺼번에 사라집니다. 두 경우를 모두 처리하기 위해 몬스터가 실제로 비활성화될 때 `OnDisable`에서 큐에 등록했습니다.

큐에 들어간 몬스터를 다른 코드에서 직접 켰다가 다시 끄면 같은 몬스터가 두 번 등록될 수 있습니다. 반환할 때마다 번호를 올리고 큐에 함께 저장했습니다. 꺼낼 때 최신 번호와 다른 항목을 건너뛰면, 중복을 제거하려고 큐 전체를 다시 검색할 필요가 없습니다.

<details>
<summary>코드 보기 · 자식 순회에서 큐로 바꾼 과정과 예외 처리</summary>

기존에는 부모 아래의 자식을 앞에서부터 순회하고, 사용할 몬스터가 없을 때만 새로 생성했습니다.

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

변경 후에는 상태이상을 정리하고 풀에 반환을 요청합니다.

```csharp
private void OnDisable()
{
    StopBurn();
    StopPoison();
    if (PoolOwner != null)
        PoolOwner.OnMonsterDisabled(this);
}
```

부모 오브젝트를 끄면 자식도 `OnDisable`을 받습니다. 이때 자식의 `activeSelf`가 참이면 부모를 켤 때 함께 활성화될 수 있어 큐에 넣지 않습니다. 부모가 꺼진 동안 누락된 반환은 필요할 때 자식 목록을 다시 확인해 복구합니다.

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

재사용 시점에 반환 번호를 확인하고, 파괴되거나 다른 풀로 옮겨진 몬스터도 건너뜁니다.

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

</details>

<details>
<summary>PlayMode 테스트 · 반환한 몬스터를 외부에서 다시 활성화하면?</summary>

몬스터 A를 반환한 뒤 외부에서 다시 활성화하고, B와 A를 차례로 반환했습니다. 큐에 남아 있는 A의 첫 번째 기록을 건너뛰고 B, A 순서로 한 번씩 꺼내는지 확인했습니다.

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

몬스터 115마리를 한 번에 반환하는 실험에서 큐가 커지며 4,224 B가 추가로 할당됐습니다. 일반 스테이지 45개의 웨이브 900개를 확인하니 한 웨이브의 최대 등장 수가 115마리였습니다. 큐에 참조와 반환 번호를 저장할 공간을 처음부터 128칸 확보했습니다.

<details>
<summary>측정표와 코드 보기 · 첫 일괄 반환에서 발생한 추가 할당</summary>

일반 스테이지 2-6에서 미리 생성한 몬스터 115마리를 반환한 프레임을 비교했습니다. 스폰 호출 12회의 할당량은 세 경우 모두 같았습니다. 반환 시 큐가 확장되는 비용을 확인하려고 초기 용량을 바꿔 다시 측정했습니다. 표의 V0는 순차 탐색, V1은 초기 용량을 128칸으로 정한 큐 방식입니다.

| 구현 | 첫 프레임 루프 할당량 | 그중 스폰 12회 할당량 |
|---|---:|---:|
| V0 순차 탐색 | 84,744 B | 21,576 B |
| 초기 큐 구현 | 88,968 B | 21,576 B |
| V1 초기 용량 128칸 | 84,744 B | 21,576 B |

```csharp
private const int InitialPoolCapacity = 128;
private readonly Queue<(Monster_Health health, int returnId)> available = new(InitialPoolCapacity);
```

초기 배열은 예열 전에 할당합니다. 몬스터 자체는 필요할 때 생성합니다. 몬스터 분열 등으로 128칸을 넘기면 큐는 다시 확장됩니다.

[첫 프레임 5회 측정값](../Data/first-return.csv)

</details>

## 3. 어떤 결과를 얻었는가?

일반적인 재사용 경로에서 **몬스터를 찾는 비용이 O(n)에서 평균 O(1)로 줄었습니다.** 오래된 반환 기록이 쌓이면 여러 항목을 건너뛸 수 있습니다. 최초 등록, 누락 복구, 풀 고갈 시 새 몬스터 생성과 스폰 초기화 비용은 이 범위에 포함하지 않았습니다.

Unity Editor에서 몬스터 100마리를 순서대로 한 마리씩 반환하고 즉시 다시 꺼내는 작업을 매 프레임 10회 반복했습니다. 처음 10마리와 마지막 10마리의 평균 스폰 시간 차이가 **7.03 µs에서 0.35 µs로 줄었습니다.**

그래프와 표에서 V0는 순차 탐색, V1은 큐 방식입니다. 스폰 시간에는 재사용 대상을 찾고 초기화한 뒤 다시 활성화하는 과정까지 포함합니다.

![재사용 순서 10구간별 평균 스폰 시간. V0는 뒤쪽일수록 길어지고 V1은 약 41마이크로초로 유지된다.](../Images/spawn-order.svg)

| Spawn 시나리오 | V0 | V1 |
|---|---:|---:|
| 평균 스폰 시간 | 44.98 µs | **41.31 µs** |
| 반환 포함 루프 평균 | 1.152 ms | 1.116 ms |
| 스폰당 할당량 | 1,786.15 B | **1,786.16 B** |

평균 스폰 시간은 한 마리당 3.67 µs(8.2%) 줄었지만 메모리 할당량은 거의 그대로였습니다. 몬스터를 한 번 꺼낼 때마다 약 1,786 B가 어디서 할당되는지 찾기 위해 스폰 초기화 과정을 따로 측정했습니다.

<details>
<summary>그래프 집계 방식과 측정 데이터</summary>

한 마리를 반환한 직후 꺼내므로 매번 비활성 몬스터는 한 마리입니다. 순차 탐색에서는 1~10번째 몬스터를 찾을 때 평균 5.5개, 91~100번째를 찾을 때 평균 95.5개의 자식을 확인합니다.

100마리를 한 차례 모두 재사용하는 데 10프레임이 걸립니다. 예열 600프레임 뒤 3,600프레임을 측정하고, 각 순환에서 같은 위치의 프레임끼리 묶었습니다. 구간별로 회차당 360프레임, 3,600회의 평균 스폰 시간을 계산한 뒤 다섯 회차의 중앙값을 비교했습니다.

[구간별 수치](../Data/spawn-order.csv) · [측정 방법](Benchmark.md)

</details>

---

[개요](../README.md)　·　[벤치마크](Benchmark.md)　·　다음 [스폰당 1,786 B가 할당된 원인](MemoryOptimization.md)
