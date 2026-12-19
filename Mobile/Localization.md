# Unity Localization과 TextMeshPro로 언어별 글꼴과 줄 간격 조정

[슛슛 히어로](../README.md)　/　Unity Localization과 TextMeshPro

## 1. 왜 사용했는가?

같은 크기의 룬 합성 버튼에 한국어와 일본어 문구는 한 줄로 들어가지만 영어 문구는 두 줄이 필요합니다. 폴백 폰트로 빠진 글자를 표시해도 번역문의 길이와 글꼴별 줄 높이는 달라집니다. 그래서 **Unity Localization의 언어 변경에 맞춰 TextMeshPro의 글꼴과 크기, 행간도 조정**했습니다.

<p align="center"><img src="../Images/rune-locales-sample.png" width="720" alt="룬 합성 버튼에 한국어 한 줄, 영어 두 줄, 일본어 한 줄이 표시된 비교 예시"></p>

*AI로 제작한 UI 샘플입니다. 왼쪽부터 한국어, 영어, 일본어로 같은 버튼의 줄바꿈을 비교했습니다.*

## 2. 어떻게 구현했는가?

`UiTypographyTheme`에 언어별로 버튼, 본문, 숫자에 쓸 글꼴과 크기를 정의했습니다. 언어를 바꿀 때마다 `UiTextStyle.Apply`가 원래 설정을 복원한 뒤 새 규칙을 적용해 이전 언어의 보정값이 누적되지 않게 했습니다. 본문과 설명문은 글꼴의 기본 줄 높이를 기준으로 행간을 보정합니다.

## 3. 어떤 결과를 얻었는가?

10개 언어를 지원하고 포르투갈어는 브라질과 포르투갈로 구분해 총 11개 로캘을 구성했습니다.

> **영어 문구 2줄** → **한국어 전환 후 1줄** → **영어로 복귀 후 2줄**

`MultilingualTypographyTests`에서는 메인 화면의 룬 합성 버튼을 복제해 언어를 전환합니다. 매번 줄 수와 글자가 그려진 영역을 계산해 문구가 잘리거나 버튼 밖으로 나가는지 검사합니다.

---

[전체 문서](../README.md)　·　[Unity Editor와 웨이브 CSV](../Tools/Waves.md)
