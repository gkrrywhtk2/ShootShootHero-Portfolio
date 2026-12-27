# 슛슛 히어로 · Unity 클라이언트 포트폴리오

**모바일 디펜스 슈팅 게임**　/　1인 개발　/　Unity · C#　/　Android · iOS

전투 중에 스킬을 골라 조합하면서 몰려오는 몬스터를 막는 게임입니다. 스킬과 몬스터의 동작부터 모바일 결제, 스테이지 제작, 출시 후 밸런스 조정에 필요한 도구까지 직접 개발했습니다.

[전투 시스템 C# 코드](https://github.com/gkrrywhtk2/ProjectS) · [몬스터 정렬](https://github.com/gkrrywhtk2/ProjectS/blob/main/Scripts/Monster/MonsterSortingOrderManager.cs#L144-L187) · [오브젝트 풀링](https://github.com/gkrrywhtk2/ProjectS/blob/main/Scripts/Monster/MonsterSpawner.cs#L236-L251) · [테스트 코드](https://github.com/gkrrywhtk2/ProjectS/tree/main/Tests)

## 1. 왜 사용했는가?

수리검과 토네이도는 공격 방식이 다르지만, 둘 다 쿨타임을 줄이는 효과가 있습니다. 이런 효과를 여러 스킬에서 함께 쓰기 위해 **ScriptableObject**로 만들었습니다.

한 웨이브에 몬스터가 최대 115마리까지 등장합니다. 오브젝트 풀을 도입한 뒤에도 재사용할 몬스터를 찾고 전투 상태를 초기화하는 비용이 남았습니다. 이 비용을 측정하려고 **Unity Editor에서 같은 전투 상황을 반복하는 도구**를 만들었습니다.

## 2. 어떻게 구현했는가?

| 순서 | 기술 문서 | 개발하면서 다룬 문제 |
| ---: | --- | --- |
| 01 | [ScriptableObject와 스킬 모듈화](Combat/Skills.md) | 쿨타임 감소 효과를 공유하면서 스킬별로 발동 시점 관리하기 |
| 02 | [공통 피해 판정과 집계](Combat/Damage.md) | 적의 남은 체력을 초과한 피해를 전투 통계에서 제외하기 |
| 03 | [Queue 기반 오브젝트 풀링](Performance/ObjectPooling.md) | 몬스터를 꺼낼 때마다 풀 전체를 훑는 비용 줄이기 |
| 04 | [컴포넌트 탐색과 ListPool](Performance/MemoryOptimization.md) | 전투 중 추가된 컴포넌트를 찾으면서 새 배열 할당 줄이기 |
| 05 | [몬스터 스폰·반환 부하 테스트](Performance/Results.md) | 반복해서 몬스터를 교체할 때와 실제 웨이브 간격으로 등장할 때 비교하기 |
| 06 | [Google·Apple 로그인](Mobile/Auth.md) | 게스트로 플레이한 기록을 유지하며 계정 연결하기 |
| 07 | [Unity IAP 결제 복구](Mobile/Purchases.md) | 상품 지급 직후 통신이 끊긴 주문 복구하기 |
| 08 | [AdMob 보상형 광고](Mobile/RewardedAds.md) | 저장에 실패해도 광고 보상은 한 번만 지급하기 |
| 09 | [Unity Localization과 TextMeshPro](Mobile/Localization.md) | 언어를 바꿔도 버튼 안에 번역 문구가 들어가게 하기 |
| 10 | [Unity Editor와 CSV](Tools/Waves.md) | 몬스터 배치표를 읽어 웨이브별로 에셋 연결하기 |
| 11 | [웹 관리자 페이지](Operations/Tables.md) | 앱 업데이트 없이 강화 비용과 보상 조정하기 |
| 12 | [개발·운영 서버 분리](Operations/Deployment.md) | 검토한 밸런스 데이터가 배포 직전에 바뀌면 반영 중단하기 |

피해 판정과 다국어 UI 문서의 `SAMPLE` 이미지는 동작을 설명하기 위해 AI로 제작했습니다.

## 3. 어떤 결과를 얻었는가?

- **스킬 개발** · 스킬 10종의 레벨별 효과 100개를 에셋 41개로 구성했습니다. 쿨타임 감소 효과 하나를 9종의 스킬에서 사용합니다.
- **스테이지 제작** · 45개 스테이지에 걸쳐 900개 웨이브를 만들었습니다. 몬스터 배치표와 Unity 에셋의 1,625개 항목이 모두 일치했습니다.
- **서비스 운영** · 강화 비용, 던전 보상 등 9종의 밸런스 테이블을 개발 서버에서 검증한 뒤 앱 업데이트 없이 운영 서버에 반영할 수 있습니다.

### 몬스터를 재사용할 때 발생하는 메모리 할당

Unity Editor에서 몬스터를 한 마리씩 풀에 돌려보낸 뒤 다시 배치했습니다. 한 프레임에 10번씩 이 작업을 반복하면서 전투 중인 몬스터 수는 100마리로 유지했습니다. [측정 도구와 실험 조건](Performance/Benchmark.md)

[큐를 도입](Performance/ObjectPooling.md)하자 몬스터 한 마리를 꺼내 배치하는 시간은 8.2% 줄었지만, 여전히 한 마리당 약 1,786 B가 할당됐습니다. [컴포넌트 탐색과 상태 초기화](Performance/MemoryOptimization.md)를 단계별로 개선한 뒤, **반환과 스폰을 포함한 측정 구간에서 프레임당 관리 메모리 할당량이 21.4 KB에서 2.4 KB로 88.9% 줄었습니다.**

<details>
<summary>단계별 측정값과 검증 방법</summary>

그래프에서 V0는 최적화 전, V1은 큐를 적용한 직후, V6는 초기화와 반환 처리까지 개선한 버전입니다.

| 측정 항목 | 최적화 전 | 큐 적용 후 | 최종 | 처음과 비교 |
| --- | ---: | ---: | ---: | ---: |
| 스폰당 관리 메모리 할당량 | 1,786.15 B | 1,786.16 B | **0.12 B** | **99.99% 감소** |
| 스폰당 평균 처리 시간 | 44.98 µs | 41.31 µs | **37.24 µs** | **17.2% 단축** |
| 반환과 스폰을 포함한 구간의 프레임당 할당량 | 21,445.09 B | 21,444.88 B | **2,384.56 B** | **88.9% 감소** |

![최적화 단계별 스폰 1회와 몬스터 반환을 포함한 한 프레임의 관리 메모리 할당량](Images/allocations.svg)

Unity Editor 6000.3.13f1 · Apple M5 · 2026.12.18

예열 후 버전별로 스폰 18만 회를 측정하고 회차별 평균 5개의 중앙값을 비교했습니다. 실제 스테이지의 등장 간격으로 반복한 실험과 측정 한계는 [최적화 결과](Performance/Results.md)에 정리했습니다.

[회차별 결과 245건](Data/runs.csv) · [프레임별 수치 784,000건](Data/frames.csv.gz) · [검증 코드](Data/verify.py)

저장소를 내려받은 뒤 최상위 폴더에서 아래 명령을 실행하면 각 버전의 프레임별 작업량을 대조하고 평균, 99번째 백분위수(P99), 할당량을 다시 계산합니다. Python 3.9 이상의 표준 라이브러리를 사용합니다.

```sh
python3 Data/verify.py
```

</details>
