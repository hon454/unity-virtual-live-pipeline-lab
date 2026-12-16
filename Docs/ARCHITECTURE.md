# 구조

지금 이 프로젝트가 어떻게 생겼는지를 적는다. 왜 그렇게 정했는지는 [Decisions](Decisions/README.md)에 있다. 구조를 바꾸는 PR은 이 문서도 함께 고친다. 아직 만들지 않은 부분은 "(계획)"으로 표시한다.

## 한눈에 보기

```mermaid
flowchart LR
    subgraph Sources["입력 (별도 프로세스)"]
        Rec["녹화 모캡 송신기<br/>BVH · 결함 주입"]
        Xs["Xsens MVN 형식 송신기"]
        Cam["웹캠 추적기<br/>얼굴 · 상체"]
    end
    subgraph Unity["Unity 제작 툴"]
        Ad["입력 어댑터<br/>IMotionSource"] --> Std["표준 모션 프레임"]
        Std --> Clean["클린업<br/>Update"]
        Clean --> Ret["리타기팅 · 아바타별 보정<br/>Update"]
        Ret --> IK["IK 보정<br/>LateUpdate"]
        IK --> Stage["무대<br/>아바타 2명 · 카메라"]
        Stage --> Out["송출 · 지연 표시"]
        Console["운영자 콘솔"] --- Stage
        Net["역할 세션<br/>Photon Fusion"] --- Stage
    end
    Rec -- UDP --> Ad
    Xs -- UDP --> Ad
    Cam -- UDP --> Ad
    Out -- Syphon --> OBS["OBS"]
```

## 코드 지도

| 위치 | 하는 일 | 상태 |
| --- | --- | --- |
| `Assets/VirtualLive/` | 이 프로젝트의 코드. 영역마다 어셈블리(asmdef) 하나 | (계획) |
| `Assets/Tests/EditMode/` | 순수 로직 테스트 | (계획) |
| `Assets/Tests/PlayMode/` | 패키지 스모크 테스트, 런타임 테스트 | 있음 |
| `Assets/Avatars/` | 아바타. `Downloaded/`는 받는 샘플(커밋 안 함) | 있음 |
| `Assets/Photon/` | Photon Fusion SDK(커밋 안 함, 설정 파일만 커밋) | 있음 |
| `MotionData/` | 커밋하는 모캡 클립과 출처 | (계획) |
| `Tools/` | Python 송신기와 추적기, 받는 스크립트, SDK 가져오기 | 받는 스크립트만 있음 |
| `Docs/` | 문서. 지도는 [AGENTS.md](../AGENTS.md) | 있음 |

어셈블리는 `VirtualLive.<영역>`으로 이름 짓고 영역은 [writing.md](Guides/writing.md) "scope"를 따른다. 표준 데이터 형식을 담는 `VirtualLive.Input` 어셈블리는 다른 영역 어셈블리를 참조하지 않는다.

## 데이터 흐름

1. 입력 프로세스(`Tools/`)가 프레임을 UDP로 보낸다. 송신 시각 t0을 싣는다.
2. 입력 어댑터가 받아 표준 모션 프레임으로 바꾼다. 수신 시각 t1을 찍는다.
3. 한 프레임 안에서 다음 순서로 처리한다.

| 단계 | 시점 | 시각 |
| --- | --- | --- |
| 클린업 | `Update` | |
| 리타기팅, 아바타별 보정 | `Update`, 클린업 다음 | t2 |
| IK 보정 | `LateUpdate` | t3 |
| 소품, 카메라 | `LateUpdate`, IK 다음 | |
| 렌더, 송출 | 렌더 끝 | t4 |

스크립트 실행 순서는 `DefaultExecutionOrder`로 고정한다. 시각의 정의는 [measurement.md](Guides/measurement.md)에 있다.

## 표준 모션 프레임

- 몸: Unity 휴머노이드 본 회전
- 얼굴: ARKit 이름의 블렌드셰이프 52개(0\~1), 머리 회전, 시선
- 프레임마다: 소스 ID, 소스 시각, 수신 시각, 관절별 신뢰도

구체적인 형식과 UDP 패킷은 M1 첫 이슈에서 ADR로 정한다(계획).

## 불변식

PR 검증과 마일스톤 검토의 기준이다. 어기는 PR은 반려한다.

1. **새 입력은 어댑터 파일 하나로 붙는다.** 새 입력 소스를 붙이려고 표준 프레임, 클린업, 리타기팅, 무대 코드를 고치지 않는다.
2. **입력 어댑터는 표준 모션 프레임만 내보낸다.** 장비별 뼈 이름이나 좌표계는 어댑터 밖으로 새지 않는다.
3. **처리 순서는 위 표 그대로다.** 본 데이터는 렌더 전에 같은 프레임 안에서 확정한다.
4. **런타임 코드는 `UnityEditor`나 Editor 어셈블리를 참조하지 않는다.**
5. **입력이 끊기거나 나빠져도 무대는 예외를 던지지 않는다.** 마지막 자세를 유지하거나 대기 자세로 넘어간다.
6. **플러그인 시스템이나 DI 프레임워크를 만들지 않는다.** 인터페이스 하나와 얇은 어댑터로 충분하다.
7. **비밀 정보와 재배포할 수 없는 파일은 저장소에 없다.**

## 경계

| 경계 | 형식 | 상태 |
| --- | --- | --- |
| 입력 프로세스 → Unity | UDP, 형식은 M1 ADR | (계획) |
| Unity → OBS | Syphon(KlakSyphon) | 패키지 확인만 함 |
| 무대 클라이언트 ↔ 원격 클라이언트(같은 맥, Photon 클라우드 경유) | Photon Fusion 2, 포즈 패킷 직접 설계 | (계획) |
