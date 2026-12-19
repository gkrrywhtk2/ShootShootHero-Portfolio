# Queue 기반 몬스터 오브젝트 풀링

[슛슛 히어로](../README.md)　/　성능 분석 및 최적화

## 1. 기존 방식의 문제

웨이브마다 몬스터를 새로 생성하는 비용을 줄이려고 처치한 몬스터를 비활성화해 두었다가 다음 스폰 때 재사용했습니다. 처음에는 스폰할 때마다 풀의 첫 번째 자식 오브젝트부터 차례로 확인하며 비활성 상태인 몬스터를 찾았습니다.

풀에 있는 몬스터 100마리 중 마지막 한 마리만 비활성 상태라면 100마리를 모두 확인해야 합니다. 어떤 몬스터를 다시 쓸 수 있는지는 비활성화되는 순간에 이미 알 수 있으니, 스폰할 때마다 처음부터 찾을 필요가 없었습니다. 그래서 몬스터가 비활성화될 때 큐에 넣어 두고 다음 스폰 때 앞에서 하나씩 꺼내 쓰도록 바꿨습니다.

## 2. 구현 과정

몬스터가 죽으면 경험치를 지급하고 사망 이펙트를 생성한 뒤에 오브젝트를 비활성화합니다. 이 시점에 맞춰 `OnDisable`에서 몬스터를 큐에 넣었습니다. 웨이브를 초기화하면서 살아 있는 몬스터를 한꺼번에 비활성화할 때도 같은 코드로 처리할 수 있었습니다.

문제는 이미 큐에 들어간 몬스터를 다른 코드에서 직접 켰다가 다시 끄는 경우였습니다. `OnDisable`이 한 번 더 호출되면서 같은 몬스터가 큐에 두 번 들어갑니다. 중복을 지우려고 큐를 처음부터 훑으면 애초에 줄이려던 탐색 비용이 다시 듭니다. 그래서 몬스터마다 반환 번호를 두고, 반환할 때마다 번호를 1씩 올려 몬스터와 함께 큐에 넣었습니다. 큐에서 꺼낼 때는 기록된 번호와 몬스터의 최신 반환 번호를 비교해 오래된 항목을 건너뛰도록 했습니다.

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

몬스터 115마리를 한꺼번에 반환했을 때 큐의 내부 배열이 늘어나면서 4,224 B가 추가로 할당됐습니다. 일반 스테이지 45개(총 900개 웨이브)에서 한 웨이브에 등장하는 몬스터는 최대 115마리였습니다. 이 수를 기준으로 큐의 초기 용량을 128칸으로 정하고 같은 조건에서 다시 측정하니 배열 확장에 따른 추가 할당이 사라졌습니다.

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

## 3. 측정 결과

일반적인 재사용 과정에서 몬스터를 찾는 시간 복잡도는 O(n)에서 평균 O(1)로 줄었습니다. 다만 오래된 반환 기록이 쌓이면 한 마리를 꺼내기 위해 여러 항목을 건너뛸 수 있습니다. 풀에 몬스터를 처음 등록하거나 누락된 반환 기록을 복구하는 비용, 풀이 비었을 때 새 몬스터를 생성하는 비용, 스폰 시 초기화 비용은 제외했습니다.

Unity Editor에서 몬스터가 풀의 앞쪽에 있을 때와 뒤쪽에 있을 때의 스폰 시간을 비교했습니다. 몬스터 100마리를 순서대로 한 마리씩 풀에 반환했다가 바로 다시 꺼내는 작업을 매 프레임 10회씩 반복했습니다. 순차 탐색에서는 풀 뒤쪽에 있는 몬스터일수록 스폰에 더 오래 걸렸습니다. 큐로 바꾼 뒤에는 처음 10마리와 마지막 10마리의 평균 스폰 시간 차이가 **7.03 µs에서 0.35 µs**로 줄었습니다.

아래 그래프와 표에서 V0는 기존 순차 탐색, V1은 큐 방식입니다. 스폰 시간에는 재사용할 몬스터를 찾고 초기화한 뒤 다시 활성화하는 과정까지 포함했습니다.

![재사용 순서 10구간별 평균 스폰 시간. V0는 뒤쪽일수록 길어지고 V1은 약 41마이크로초로 유지된다.](../Images/spawn-order.svg)

| Spawn 시나리오 | V0 | V1 |
|---|---:|---:|
| 평균 스폰 시간 | 44.98 µs | **41.31 µs** |
| 반환 포함 루프 평균 | 1.152 ms | 1.116 ms |
| 스폰당 할당량 | 1,786.15 B | **1,786.16 B** |

평균 스폰 시간은 한 마리당 3.67 µs(8.2%) 줄었지만 메모리 할당량은 거의 그대로였습니다. 다음 단계에서는 한 마리당 약 1,786 B가 할당되는 원인을 찾기 위해 스폰 초기화 과정을 따로 측정했습니다.

<details>
<summary>그래프 집계 방식과 측정 데이터</summary>

한 마리를 반환한 직후 꺼내므로 매번 비활성 몬스터는 한 마리입니다. 순차 탐색에서는 1~10번째 몬스터를 찾을 때 평균 5.5개, 91~100번째를 찾을 때 평균 95.5개의 자식을 확인합니다.

100마리를 한 차례 모두 재사용하는 데 10프레임이 걸립니다. 예열 600프레임 뒤 3,600프레임을 측정하고, 각 순환에서 같은 위치의 프레임끼리 묶었습니다. 구간별로 회차당 360프레임, 3,600회의 평균 스폰 시간을 계산한 뒤 다섯 회차의 중앙값을 비교했습니다.

[구간별 수치](../Data/spawn-order.csv) · [측정 방법](Benchmark.md)

</details>

---

[개요](../README.md)　·　[벤치마크](Benchmark.md)　·　다음 [스폰당 1,786 B가 할당된 원인](MemoryOptimization.md)
