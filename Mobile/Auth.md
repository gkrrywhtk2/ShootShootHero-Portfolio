# Google·Apple 네이티브 로그인과 게스트 계정 연결

[슛슛 히어로](../README.md)　/　Google·Apple 로그인

## 1. 왜 사용했는가?

게스트로 여러 스테이지를 클리어한 뒤 Google이나 Apple 계정을 연결해도 같은 캐릭터와 재화로 플레이할 수 있어야 합니다. 첫 화면에서 로그인할 때는 기존 계정의 데이터를 불러옵니다. 게임 설정에서 연결할 때는 **현재 게스트의 진행 기록을 유지하고 로그인 수단을 추가**합니다.

## 2. 어떻게 구현했는가?

Android에서는 Credential Manager로 Google 로그인을 구현했습니다. iOS에서는 Google Sign-In과 Apple의 AuthenticationServices를 연동했습니다. Unity의 `GuestAccountView`는 인증 창이 열린 동안 중복 입력을 막고, 인증을 취소하면 연결 버튼을 다시 활성화합니다.

> **게스트 진행 기록 저장** → **진행 중인 요청 완료 대기** → **같은 계정인지 확인 후 연결**

`GuestLoginSession.PrepareProviderLinkAsync`는 진행 기록을 저장한 뒤 새 요청을 잠시 막습니다. 진행 중인 요청이 끝나면 인증을 시작한 플레이어와 현재 플레이어가 같은지 확인합니다.

## 3. 어떤 결과를 얻었는가?

인증 도중 플레이어가 바뀌면 연결을 중단해 다른 계정에 기존 진행 기록이 섞이는 일을 막았습니다. `GuestLoginSessionTests`에서는 연결을 마친 게스트의 자동 로그인 정보만 지우고 다른 게스트의 정보는 유지하는지 검사합니다.

---

[전체 문서](../README.md)　·　[Unity IAP 결제 복구](../Mobile/Purchases.md)
