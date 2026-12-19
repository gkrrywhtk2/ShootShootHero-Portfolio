# 게스트 진행 기록을 유지하는 Google·Apple 계정 연결

[슛슛 히어로](../README.md)　/　Google·Apple 로그인

게스트로 여러 스테이지를 클리어한 뒤 설정에서 Google이나 Apple 계정을 연결해도 같은 캐릭터와 재화로 플레이할 수 있어야 합니다. 이를 위해 첫 화면에서 기존 계정으로 로그인하는 경우와 게임 안에서 현재 게스트 계정에 로그인 수단을 추가하는 경우를 구분했습니다.

> **게스트 진행 기록 저장** → **진행 중인 요청 완료 대기** → **같은 계정인지 확인 후 연결**

## 네이티브 로그인 결과를 Unity에서 처리

Android에서는 Credential Manager로 Google 로그인을 구현했습니다. iOS에서는 Google Sign-In과 Apple의 AuthenticationServices를 연동했습니다. Unity의 `GuestAccountView`는 인증 창이 열려 있는 동안 추가 입력을 막고, 사용자가 취소하면 다시 연결할 수 있게 버튼을 활성화합니다.

## 계정 전환 중 저장 요청이 겹치는 경우

`GuestLoginSession.PrepareProviderLinkAsync`는 연결 직전에 진행 기록을 저장합니다. 이어서 새 요청을 잠시 막고 진행 중인 요청이 끝나기를 기다립니다. 그사이 플레이어가 바뀌면 연결을 중단해 다른 계정에 이전 플레이 기록이 섞이는 것을 방지합니다.

---

[전체 문서](../README.md)　·　[Unity IAP 결제 복구](../Mobile/Purchases.md)
