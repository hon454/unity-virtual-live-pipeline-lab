# Unity 버추얼 라이브 파이프라인 실험실

**모션캡처 입력이 끊기고 가려지고 떨려도 무대 화면을 지키는 Unity 6.7 버추얼 라이브 제작 툴입니다.** 녹화 모캡을 실시간 스트림처럼 받아 체형이 다른 VRM 아바타 두 명에 입히고 OBS로 송출합니다. 모캡 장비 없이 녹화 데이터, 웹캠, 맥북 한 대로 만들었습니다.

https://github.com/user-attachments/assets/cb2229a3-2131-4e55-b89d-f8e5facd001f

38초 하이라이트입니다([원본](Docs/Evidence/2026-12-21-readme-media/highlight.mp4)). 두 아바타가 같은 안무를 추는 동안 무대가 받는 입력이 BVH에서 MVN 형식, VMC로 바뀝니다(셋 다 같은 녹화를 보냅니다). 이어서 끊김·가림과 떨림을 넣은 채 클린업(메우기와 떨림 필터)을 껐다 켜 전후를 보입니다. 끝에서는 맥용 빌드의 카메라 디렉터가 컷하고 에디터의 무대가 따라 바뀝니다. 왼쪽이 운영자 콘솔, 오른쪽 위가 무대 송출, 아래 가운데가 디렉터 화면이고 가운데 자막이 장면과 단계를 알립니다.

웹캠 입력과 대기 자세까지 여덟 장면을 이어 찍은 [종합 시연(151초)](https://github.com/user-attachments/assets/9998d211-0223-4a87-bae5-292b84905f38)도 있습니다([원본](Docs/Evidence/2026-12-21-m5-demo/demo.mp4)). 사람 영상을 싣지 않으려고 웹캠 장면은 추적 결과를 랜드마크 선으로만 그렸습니다.

| 새 입력을 붙일 때 | 끊김·가림에서 돌아올 때 | 다른 클라이언트의 디렉터까지 | 키가 21 cm 다른 두 아바타 |
| :---: | :---: | :---: | :---: |
| [공통 코드 변경 **0줄**](#입력-어댑터의-공통-코드-변경) | [튐 **133.6° → 29.7°**/프레임](#클린업-전후-섞인-결함) | [지연 평균 **188 ms**, 컷 지연 **90 ms**](#역할-세션-원격-지연과-네트워크-흔들림) | [방향 오차 평균 **2.2°**](#리타기팅-방향-오차) |
| 어댑터를 붙인 PR 넷 모두 | 한 프레임에 뼈 방향이 바뀐 최대 각, 클린업 끔 → 켬 | 맥 한 대, Photon 클라우드 경유 | 주요 뼈 9개, 표본 1152개 |

입력 장비가 바뀔 때와, 카메라 디렉터가 Photon 클라우드 건너 다른 클라이언트에 있을 때도 무대 화면을 지키는 방법을 아래 세 절에 적었습니다.

## 실시간 모션 파이프라인

[![입력을 BVH에서 MVN 형식으로 바꿔도 두 아바타가 춤을 잇는 화면](https://github.com/user-attachments/assets/a912b054-6701-433d-bd04-97bca0d4c6e4)](Docs/Evidence/2026-12-21-readme-media/input-switch.gif)

콘솔의 입력 칸이 bvh에서 mvn으로 바뀌어 소스와 포트가 달라져도 두 아바타가 춤을 잇습니다.

- **입력 넷, 경로 하나:** 장비 대신 송신기(Python 프로세스)가 녹화(BVH)를 실시간처럼 보내고, 같은 녹화를 MVN 실시간 스트림 형식과 VMC 프로토콜로도 보냅니다. 넷째 입력은 웹캠입니다. 입력마다 자기 어댑터 하나를 거쳐 같은 표준 모션 프레임이 되고, 그 뒤 단계는 입력이 무엇인지 모릅니다. Play 중에 운영자 콘솔에서 입력을 바꾸면 마지막 자세에서 섞어 넘어갑니다.
- **재지 않는 뼈는 클린업이 세웁니다:** 입력이 재지 않는 뼈는 표준 프레임에 "추적하지 않음"으로 표시되고, 클린업이 대기 자세로 채웁니다([ADR-0005](Docs/Decisions/0005-untracked-bones.md)).
- **체형이 다른 두 아바타:** Humanoid 근육 공간을 거쳐 키가 21 cm 다른 두 아바타에 같은 프레임을 입히고, 발 고정이 디딘 발을 바닥에 붙입니다.

<details>
<summary>자세히: 표준 프레임에 담는 것, 재지 않는 뼈의 예</summary>

- 표준 모션 프레임은 Humanoid 뼈 회전, 엉덩이 위치, 시각, 뼈별 신뢰도를 담습니다. 입력마다의 전송 형식과 담는 칸은 ["잰 것"의 표](#입력-어댑터의-공통-코드-변경)에 있습니다.
- 재지 않는 뼈의 예는 웹캠의 다리와 엉덩이, 화면 밖으로 나간 팔, 다리를 재지 않아 identity로 보내는 VMC Performer 역할 도구(VMC로 모션을 보내는 외부 도구)의 다리입니다. 대기 자세는 선 다리와 내린 팔입니다.

</details>

## 견고성과 측정

[![같은 결함 입력을 받은 보정 끈 무대와 켠 무대](https://github.com/user-attachments/assets/9fc4c68c-540c-4e2c-89e1-597e55e35db3)](Docs/Evidence/2026-12-21-readme-media/cleanup.gif)

보정(클린업과 발 고정)을 끈 무대(왼쪽)와 켠 무대(오른쪽)가 같은 결함 입력(끊김, 왼팔 가림, 떨림)의 같은 프레임을 받습니다. 끄면 입력이 돌아오는 순간 자세가 한 프레임에 건너뛰고 관절이 떨립니다. 20초 전체는 [전후 영상](https://github.com/user-attachments/assets/5476cd90-6efa-4cc5-be0d-e3555fb9a484)에 있습니다([원본](Docs/Evidence/2026-12-17-readme-demo/correction.mp4)).

- **결함을 일부러 넣습니다:** 송신기가 시드를 고정해 끊김, 관절 묶음 가림, 관절 회전 떨림을 넣습니다. 그래서 같은 결함 입력으로 클린업 전후를 비교합니다.
- **클린업이 버팁니다:** 끊기거나 가려진 동안 마지막 자세로 메우고 돌아올 때 0.3초에 걸쳐 섞으며, 떨림은 관절마다 One Euro filter로 줄입니다. 깨진 패킷과 NaN이 들어와도 예외 없이 마지막 자세를 지킵니다.
- **조건과 재현 방법이 붙은 측정:** 복귀 튐, 떨림, 리타기팅 오차, 디렉터 화면까지의 지연을 잰 값마다 조건과 재현 방법을 붙였습니다(아래 ["잰 것"](#잰-것)). 역할 세션은 망에 지연과 패킷 잃음을 걸어 버티는 정도를 쟀습니다. 필터 지연으로 원본과의 자세 오차 평균이 3.71°에서 8.01°로 늘어난 대가도 같은 자리에 적었습니다.

## 라이브 운영 도구

[![맥용 빌드의 디렉터가 컷하면 오퍼레이터의 무대 송출이 따라 바뀌는 화면](https://github.com/user-attachments/assets/debf48a0-047f-46c9-80f6-d3787e9bf744)](Docs/Evidence/2026-12-21-readme-media/director-cut.gif)

위는 오퍼레이터의 무대 송출, 아래 왼쪽은 디렉터 앱, 아래 오른쪽은 역할 상자(역할, 세션 상태, 컷 지연을 보이는 칸)입니다. 디렉터가 `LowAngle`과 `Wide`로 컷합니다.

- **운영자 콘솔:** Play 중에 입력, 카메라 구도, 클린업 스위치, 송신기의 결함을 바꾸고 입력 상태와 지연을 봅니다. 입력 전환과 클린업·보정 스위치는 섞어 넘어가 무대가 튀지 않고, 카메라는 컷합니다.
- **역할 세션:** 운영자 콘솔을 쓰는 에디터 쪽이 모션 오퍼레이터입니다. 오퍼레이터가 입힌 자세를 Photon Fusion 2 Shared 모드로 맥용 빌드의 카메라 디렉터에게 보냅니다. 디렉터는 지터 버퍼로 고르게 편 자세를 같은 클린업, 리타기팅, 무대에 넣고, 디렉터가 컷하면 오퍼레이터의 송출 화면이 따라 바뀝니다.
- **무대와 송출:** 툰 캐릭터 기준 조명을 두고 아바타를 Unity Toon Shader로 그립니다. 무대 카메라의 화면은 Syphon으로 OBS에 보내고, 화면 구석에 입력 수신부터 렌더 끝까지의 지연을 보입니다. 입힌 자세를 VMC로 내보낼 수도 있습니다.
- **명령 하나로 뜨는 데모:** `python3 Tools/run_demo.py` 하나로 송신기와 무대가 함께 뜹니다(아래 ["직접 돌려 보기"](#직접-돌려-보기)).

<details>
<summary>자세히: 콘솔의 스위치, 무대를 만드는 법, VMC 출력</summary>

- 콘솔에서는 Play 중에 입력을 고르고, 구도를 컷하고(키 1·2·3), 메우기·떨림 필터·발 고정·대기 자세를 켜고 끄고, 실행 중인 송신기의 결함을 켜고 끕니다.
- 무대는 바닥, 툰 캐릭터 기준 조명, 포스트 프로세싱, 카메라 구도 셋을 런타임에 코드로 만들고, VRM 재질을 불러올 때 Unity Toon Shader로 바꿉니다.
- VMC 출력을 켜면 VMC Marionette 역할 도구(VMC로 모션을 받는 외부 도구)의 아바타가 무대의 춤을 따라 춥니다.

</details>

## 구조

```mermaid
flowchart TB
    subgraph Sources["입력 (별도 프로세스)"]
        direction LR
        Rec["녹화 송신기<br/>BVH · MVN 형식 · VMC<br/>결함 주입"]
        Cam["웹캠 추적기<br/>상체 · 얼굴"]
    end
    subgraph Unity["Unity 제작 툴 (역할 세션에서는 모션 오퍼레이터)"]
        direction LR
        Ad["입력 어댑터<br/>IMotionSource"] --> Std["표준 모션 프레임<br/>신뢰도 · 추적하지 않음"]
        Std --> Clean["클린업<br/>메우기 · 떨림 필터 · 대기 자세"]
        Clean --> Ret["Humanoid 리타기팅"]
        Ret --> IK["IK 보정<br/>발 고정"]
        IK --> Stage["무대<br/>VRM 아바타 2명 · 카메라"]
        Stage --> Out["Syphon 송출<br/>지연 표시"]
        Console["운영자 콘솔"] --- Stage
        Ret -- "입힌 프레임" --> Role["역할 세션"]
        Ret -- "입힌 프레임" --> VmcOut["VMC 출력<br/>기본 꺼짐"]
        Role -- "디렉터 컷 · 컷 잠금" --> Stage
    end
    Rec -- "UDP 39600 · 9763 · 39539" --> Ad
    Cam -- "UDP 39700" --> Ad
    Console -- "UDP · 결함 제어" --> Rec
    Out --> OBS["OBS"]
    VmcOut -- "UDP · OSC" --> VmcTool["VMC 받는 도구"]
    Role -- "포즈 패킷 · 비신뢰 RPC" --> Cloud["Photon 클라우드<br/>Fusion 2 Shared 모드"]
    Cloud -- "컷 · 신뢰 RPC" --> Role
    subgraph Director["카메라 디렉터 (맥용 빌드)"]
        direction LR
        Remote["원격 입력<br/>지터 버퍼 · 보간"] --> DStage["같은 클린업 · 리타기팅 · 무대"]
        DCut["컷 키 1·2·3"] --- DStage
    end
    Cloud -- "포즈 패킷" --> Remote
    DCut -- "컷" --> Cloud
```

모든 상자와 선은 만든 것입니다. 만들지 않은 것이 생기면 회색 점선으로 그립니다.

- **입력의 경계:** 장비마다의 뼈 이름, 좌표계, 패킷 형식은 그 어댑터 파일 안에만 있습니다. 송신기와 무대 사이의 형식은 [ADR-0001](Docs/Decisions/0001-motion-input-wire-format.md)에 있습니다.
- **처리 순서:** 클린업과 리타기팅이 `Update`에서 컨트롤 리그를 움직이고, UniVRM이 `LateUpdate`에서 실제 뼈를 확정한 뒤 발 고정이 그 뼈를 고치고 무대 카메라와 송출이 따릅니다. 순서는 `DefaultExecutionOrder`로 고정했습니다.
- **역할 세션:** 오퍼레이터는 입힌 프레임을 포즈 패킷 하나(모든 뼈와 얼굴, 388바이트)로 비신뢰 RPC에 싣고, 잃으면 두 화면의 구도가 달라지는 컷은 신뢰 RPC에 싣습니다. 디렉터의 원격 입력도 `IMotionSource`라 그 뒤 단계는 오퍼레이터와 같습니다. 패킷 형식은 [ADR-0004](Docs/Decisions/0004-pose-packet.md)에 있습니다.

계층, 어셈블리 참조, 실행 순서 값, 지켜야 할 불변식은 [ARCHITECTURE.md](Docs/ARCHITECTURE.md)에 있습니다.

## 잰 것

대표 값만 둡니다. 측정 규약은 [measurement.md](Docs/Guides/measurement.md)에, 표 전체는 각 항목의 링크에 있습니다. 항목마다 결과를 먼저 적고 조건과 재현은 접어 두었습니다.

### 입력 어댑터의 공통 코드 변경

네 입력은 같은 경로로 들어옵니다.

| 입력 | 전송 | 담는 칸 | 어댑터 | 공통 코드 변경 |
| --- | --- | --- | --- | --- |
| 녹화(BVH) | UDP joint stream, 39600 | 몸(뼈 회전, 엉덩이 위치), 신뢰도(가린 관절만 0) | [`BvhUdpMotionSource.cs`](Assets/VirtualLive/Input/Bvh/BvhUdpMotionSource.cs) | 0줄(PR #43) |
| MVN 형식 | UDP MVN 실시간 스트림, 9763 | 몸, 신뢰도(빠진 분절 0) | [`MvnUdpMotionSource.cs`](Assets/VirtualLive/Input/Mvn/MvnUdpMotionSource.cs) | 0줄(PR #156) |
| VMC | OSC 1.0 over UDP, 39539 | 몸, 신뢰도(0.1초 안에 받은 뼈 1). 정확히 identity로 오는 다리는 추적하지 않음 | [`VmcUdpMotionSource.cs`](Assets/VirtualLive/Input/Vmc/VmcUdpMotionSource.cs) | 0줄(PR #164) |
| 웹캠 | UDP webcam stream 버전 2, 39700 | 상체, 얼굴(블렌드셰이프 52개, 머리 회전, 시선), 신뢰도. 팔의 화면 안 방향은 몸 점의 이미지 좌표로, 깊이는 세계 좌표로 잡음. 다리, 엉덩이, 화면 밖 팔은 추적하지 않음 | [`WebcamUdpMotionSource.cs`](Assets/VirtualLive/Input/Webcam/WebcamUdpMotionSource.cs) | 코드 0줄(PR #175. 표준 프레임의 얼굴 칸 주석만 +4 −3줄) |

- **결과:** 네 입력 모두 어댑터를 붙인 PR에서 공통 코드가 0줄 바뀌었습니다. 어댑터를 붙인 뒤 웹캠을 쓸 만하게 만들면서 공통 코드가 바뀐 것은 모두 어느 입력에나 같이 걸리는 규칙입니다: 신뢰도 문턱(PR #179), 아바타 어깨 너비에 맞춘 손 위치(PR #232), 입력 전환 섞기(PR #235), 추적하지 않는 뼈([ADR-0005](Docs/Decisions/0005-untracked-bones.md)). 넷 다 입력 이름으로 갈리지 않습니다.

<details>
<summary>조건과 재현</summary>

- **조건:** "공통 코드 변경"은 그 어댑터를 붙인 PR에서 표준 프레임, 공통 UDP 수신, 다른 어댑터, 클린업, 리타기팅, 무대 파일의 바뀐 줄을 센 것입니다.
- **재현:** `gh pr diff <PR 번호>`로 그 PR이 바꾼 파일과 줄을 봅니다. PR 번호는 표의 마지막 칸에 있습니다.

</details>

### 리타기팅 방향 오차

- **결과:** 평균 2.2°, 최대 11.4°(AvatarSample_A의 엉덩이→목).

<details>
<summary>조건과 재현</summary>

- **조건:** 짧은 춤 클립(`dataset-1_dance-short_normal_001.bvh`) 64프레임(1초마다), 무대의 두 아바타, 주요 뼈 9개(엉덩이→목, 위·아래팔, 허벅지, 정강이)의 방향을 BVH 원본 관절 위치로 계산한 방향과 비교했습니다. 표본 1152개, 손 위치 보정은 끄고 쟀습니다.
- **재현:** PlayMode 테스트 `RetargetTests.Retarget_RecordedClip_BothStageAvatarsFollowSourceBoneDirections`. 아바타를 바꾸기 전 값과 경위는 [M2 개발 로그](Docs/DevLog/M2.md) "잰 것"에 있습니다.

</details>

### 클린업 전후, 섞인 결함

- **결과:** 끊김·가림에서 돌아온 뒤 0.5초 안의 최대 튐이 133.6°/프레임에서 29.7°로 줄었습니다(같은 틱 원본 39.6°). 떨림 RMS는 8308에서 3460 °/s²로 줄었습니다(원본 3239). 대신 필터 지연으로 원본과의 자세 오차 평균이 3.71°에서 8.01°로 늘었습니다. 클린업이 받은 프레임을 입히기까지 더하는 시간은 실시간 측정에서 보이지 않았습니다([지연 표](Docs/Evidence/2026-12-16-cleanup-compare/latency.md)).

<details>
<summary>조건과 재현</summary>

- **조건:** 짧은 춤 클립 송신기 출력 26.7초(시퀀스 2450\~3249)에 시드 24의 끊김(1초)·왼팔 가림(1.5초)·떨림(RMS 3°, 2초)을 넣고, 클린업 끔과 메우기+One Euro filter 기본값(1 Hz, β 0.01)을 프레임 단위로 재생해 비교했습니다. 두 아바타의 주요 뼈 9개, 발 고정 끔.
- **재현:** `python3 Tools/compare_cleanup.py`, 실행 라벨 `78-cleanup-compare-1`. 결함과 설정마다의 [비교 표](Docs/Evidence/2026-12-16-cleanup-compare/results.md)와 차트는 [M2 개발 로그](Docs/DevLog/M2.md) "잰 것"에 있습니다.

</details>

### 역할 세션 원격 지연과 네트워크 흔들림

| 프리셋 | 건 흔들림(한 방향) | 원격 지연 평균(ms) | 최대(ms) | 멈춘 프레임 |
| --- | --- | ---: | ---: | ---: |
| none | 0 ms ±0 ms, 잃음 0% | 188.3 | 214.7 | 9 |
| lan | 20 ms ±5 ms, 잃음 0% | 187.4 | 217.6 | 0 |
| wifi | 50 ms ±20 ms, 잃음 1% | 219.1 | 239.7 | 15 |
| bad | 150 ms ±50 ms, 잃음 5% | 290.7 | 310.0 | 25 |

- **결과:** 흔들림이 없을 때 디렉터 화면은 오퍼레이터가 받은 프레임보다 평균 188.3 ms 늦습니다. bad에서는 290.7 ms로 늘고 입력이 멈춘 프레임이 약 29초에 25개입니다. 컷 지연(디렉터의 컷 → 오퍼레이터 송출 화면)은 흔들림 없이 평균 90.0 ms, 최대 96.3 ms입니다.

<details>
<summary>조건과 재현</summary>

- **조건:** 2026-12-17, 맥 한 대(arm64, macOS 27.2.1)에서 에디터 Play가 오퍼레이터, 맥용 빌드가 디렉터로 Photon 클라우드의 Shared 세션 하나에 붙었습니다. 입력은 BVH 녹화입니다. 원격 지연은 오퍼레이터의 수신(t1)부터 디렉터 화면의 렌더 끝(t4)까지입니다. `Tools/net_impair.py`가 이 맥에서 나가는 Photon UDP에만 흔들림을 걸어 포즈는 한 번 흔들립니다. 프리셋마다 약 30초, 재생 지연은 자동(66.7 ms)입니다. 같은 맥이라 두 프로세스와 에디터의 부하가 섞입니다.
- **재현:** `python3 Tools/run_demo.py --role-session --inputs bvh,vmc`로 두 클라이언트를 띄우고, 프리셋마다 `sudo python3 Tools/net_impair.py on <프리셋>`을 건 뒤(끝나면 `off`) `python3 Tools/net_check_table.py --label <실행 라벨>`로 표를 만듭니다. 실행 라벨 `m4-net-check-1`. 받음·늦음·잃음 열까지 담은 표와 조건은 [이슈 #189의 결과 댓글](https://github.com/hon454/unity-virtual-live-pipeline-lab/issues/189#issuecomment-7808720435)과 [M4 개발 로그](Docs/DevLog/M4.md) "잰 것"에 있습니다.

</details>

## 만든 방식

사람이 방향과 판단을 맡고, 구현과 검증은 AI 에이전트 세션(맥락을 따로 가진 에이전트 실행 하나)이 했습니다. 이슈 하나를 구현 세션 하나가 브랜치에서 PR 하나로 만들고, 코드를 고치지 않는 독립 검증 세션이 테스트를 다시 돌려 완료 기준마다 판정한 뒤, 조정 세션이 합칩니다. 사람은 목표와 완료 기준을 정하고, 그 뒤로는 미리 적어 둔 "멈추는 조건"(사람의 결정이나 손이 필요한 일)에서만 개입합니다. 아래 표의 왼쪽이 그 일입니다([workflow.md](Docs/Guides/workflow.md)).

| 사람이 한 일 | 에이전트 세션이 한 일 |
| --- | --- |
| 마일스톤 목표와 완료 기준 정하기 | **조정 세션:** 이슈를 고르고 구현·검증 세션을 시작, 통과한 PR 병합, 진행판 갱신 |
| 결정 기록([ADR](Docs/Decisions/README.md)) 승인 | **구현 세션:** 이슈 하나를 브랜치에서 구현하고 테스트와 함께 PR 열기 |
| 시각 다듬기의 전후 선택, 에셋 최종 선택 | **검증 세션(Opus 모델):** 코드를 고치지 않고 테스트를 다시 돌려 완료 기준마다 판정(통과, 보완 필요, 반려) |
| 마일스톤마다 직접 돌려 보는 플레이테스트 | **마일스톤 검토 세션(Fable 모델):** 마일스톤 끝에 변경 전체를 읽고 불변식, 계층 경계, 중복을 검토 |
| 시연 영상 녹화, 개발 로그 고치기와 승인 | 개발 로그 초안, 플레이테스트 피드백을 이슈로 바꾸기 |

첫 커밋(2026-12-16)부터 태그 `m5`(2026-12-21)까지 엿새 동안 PR 141개를 합치고 이슈 154개를 닫았으며 ADR 6건을 남겼습니다. M4에서는 PR 49개 가운데 7개가 검증에서 "보완 필요" 판정을 받아 고친 뒤 합쳐졌습니다([M4 개발 로그](Docs/DevLog/M4.md) "막힌 것과 푼 방법").

[![진행판 M4 탭이 0 / 12에서 59 / 59까지 채워지는 타임랩스](https://github.com/user-attachments/assets/27a9c277-b7f2-468b-98b9-e4f71f0e2a02)](Docs/Evidence/2026-12-21-readme-media/board-timelapse.gif)

진행판은 조정 세션이 GitHub 이슈와 PR의 상태를 비추어 그리는 한 장짜리 판입니다. 원본은 GitHub이고, 사람은 맨 위 "기다리는 결정"만 보면 됩니다. 위 그림은 조정 세션이 진행판을 실제로 고친 이력을 순서대로 다시 그린 것입니다. M4 탭이 처음 생긴 때(닫힌 이슈 0 / 전체 12)부터 끝난 때(59 / 59)까지이고, 이슈가 더해지며 전체 수가 12에서 59로 자랍니다.

<details>
<summary>글자가 읽히는 정지 화면: 사람의 결정 둘을 기다리던 순간</summary>

[![56 / 58에서 사람의 결정 둘을 기다리는 진행판](https://github.com/user-attachments/assets/f3dda23a-a912-4c22-aac9-84ae140a386d)](Docs/Evidence/2026-12-21-readme-media/board-waiting.png)

2026-12-18의 진행판입니다. 이슈 58개 가운데 56개가 닫힌 채로 사람의 결정 둘(M4 플레이테스트, 개발 로그 초안 PR)을 기다리고 검증 세션 하나가 돌고 있습니다.

</details>

## 범위와 한계

포즈 인식 모델 학습, 무대 모델링과 유료 에셋, 웹캠 전신 추적, 기능만 많은 UI는 만들지 않습니다. 무대는 기본 도형으로 두고, 시각 품질은 조명, 포스트 프로세싱, 카메라 구도에 정해진 시간만 씁니다. 캐릭터 화면 품질만 그 예외로 따로 시간을 들입니다([ADR-0003](Docs/Decisions/0003-character-quality-milestone.md), [ADR-0002](Docs/Decisions/0002-visual-quality-budget.md)를 대체).

확인한 조건의 한계는 이렇습니다.

- **실제 모캡 장비로 검증하지 않았습니다.** MVN 형식과 VMC 입력은 같은 녹화를 그 형식으로 바꿔 보내는 직접 만든 송신기로 확인했습니다. MVN 형식은 명세에 기준 자세의 정면이 없어 송신기와 같은 축 가정을 씁니다([ARCHITECTURE.md](Docs/ARCHITECTURE.md) "MVN 어댑터"). VMC만 기존 도구 하나와 두 방향으로 주고받아 회전 축과 좌우가 맞는 것을 봤습니다([기록](Docs/Evidence/2026-12-18-vmc-tool/README.md)).
- **역할 세션은 맥 한 대에서 돌렸습니다.** 에디터와 맥용 빌드 두 클라이언트가 같은 맥에서 Photon 클라우드를 거쳐 만났습니다. 두 프로세스와 에디터의 부하가 섞이고, 망의 지연과 잃음은 도구로 건 것입니다.
- **웹캠은 상체와 얼굴만 잽니다.** 다리와 엉덩이는 대기 자세로 채웁니다.

## 직접 돌려 보기

```bash
python3 Tools/run_demo.py
```

BVH 송신기를 백그라운드로 켜고, 이 프로젝트를 연 Unity 에디터(없으면 새로 엽니다)에서 데모 장면을 열어 Play 모드로 들어갑니다. Ctrl+C로 끝내면 송신기와 Play 모드도 함께 멈춥니다. 아바타 파일이 없으면 받는 명령을 알려 주고 멈춥니다(`python3 Tools/fetch_avatars.py`, VRoid 샘플은 로그인이 필요해 사람이 받습니다). 데모에는 Photon SDK가 필요 없습니다.

<details>
<summary>실행 옵션: 다른 입력, 웹캠, 역할 세션, 망 흔들림</summary>

| 붙이는 옵션 | 하는 일 |
| --- | --- |
| `--input mvn`, `--input vmc` | 같은 클립을 MVN 실시간 스트림 형식(UDP 9763)이나 VMC 프로토콜(OSC over UDP 39539)로 보내고 무대도 그 형식을 받습니다. 결함은 BVH처럼 콘솔의 결함 칸으로 켜고 끕니다 |
| `--inputs bvh,vmc` | 송신기 여럿을 함께 띄우고, Play 중에 콘솔의 입력 버튼으로 바꿉니다 |
| `--input webcam` | 송신기 대신 웹캠 추적기(UDP 39700)를 띄워 두 아바타가 사람의 상체와 얼굴을 따라 합니다(`--camera`로 카메라 번호). 처음 한 번 가상 환경과 모델을 준비합니다(아래) |
| `--role-session` | 에디터를 오퍼레이터로, 맥용 빌드를 디렉터로 같은 Photon 세션에 띄웁니다(`--session`으로 이름, 없으면 실행마다 새로). Photon SDK와 App ID(아래 "환경")와 빌드가 필요하고, 빌드가 없으면 빌드 명령을 알려 주고 멈춥니다 |
| `--receive-impairment wifi` | 역할 세션에서 디렉터가 받은 포즈에 지연·흔들림·잃음을 흉내 냅니다(`none`, `lan`, `wifi`, `bad`). 실제 UDP에 거는 것은 `sudo python3 Tools/net_impair.py on wifi`(거둘 때 `off`)입니다 |

나머지 옵션은 `python3 Tools/run_demo.py --help`에 있습니다.

</details>

<details>
<summary>웹캠 추적기 준비</summary>

```bash
python3 -m venv Tools/webcam/.venv
Tools/webcam/.venv/bin/pip install -r Tools/webcam/requirements.txt
python3 Tools/fetch_webcam_models.py
```

카메라가 없거나 권한이 없어 추적기가 멈추면 그 이유를 한 줄로 찍고 끝납니다.

</details>

## 개발 로그

| 마일스톤 | 한 줄 | 글 |
| --- | --- | --- |
| M1 | 녹화 안무를 실시간처럼 받아 두 아바타가 같은 프레임에 추고 OBS로 나가기까지 | [M1 개발 로그](Docs/DevLog/M1.md) |
| M2 | 송신기가 넣은 끊김·가림·떨림을 클린업과 발 고정으로 버티고, 운영자 콘솔에서 켜고 끄기까지 | [M2 개발 로그](Docs/DevLog/M2.md) |
| M3 | 툰 주광, Unity Toon Shader, 캐릭터·세트 조명 나누기로 얼굴과 흰 옷이 제 색으로 보이기까지 | [M3 개발 로그](Docs/DevLog/M3.md) |
| M4 | MVN 형식, VMC, 웹캠을 어댑터 하나씩으로 붙이고, 맥용 빌드의 카메라 디렉터가 Photon 세션으로 같은 무대를 보고 컷하기까지 | [M4 개발 로그](Docs/DevLog/M4.md) |
| M5 | 재지 않는 뼈를 표준 프레임에 표시하고, README를 다시 짜 종합 시연으로 열기까지 | [M5 개발 로그](Docs/DevLog/M5.md) |

## 출처와 라이선스

이 저장소의 코드는 [MIT](LICENSE)입니다. 아래 데이터와 에셋은 예외이며 각자의 라이선스를 따릅니다. 전체 목록과 저장소에 넣는지 여부는 [Docs/Assets.md](Docs/Assets.md)에 있습니다.

- **모션 데이터:** [Bandai-Namco-Research-Motiondataset](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) © 2022 Bandai Namco Research Inc., [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). 춤 클립 두 개를 [MotionData/](MotionData/BandaiNamco/README.md)에 그대로 넣었습니다. 그 클립에서 만든 테스트 고정값(`Assets/Tests/EditMode/Fixtures/`의 `joint_stream_v1_*.bytes`, `Assets/Tests/PlayMode/Fixtures/`의 `retarget_short_clip*`)도 같은 CC BY-NC 4.0입니다. 비상업 용도로만 씁니다.
- **아바타:** 무대의 VRoid AvatarSample_A, AvatarSample_C — VRoid Project, [VRoid 샘플 모델 이용 조건](https://vroid.pixiv.help/hc/ja/articles/4402394424089). M1 기록과 시연 영상의 Seed-san © VirtualCast, Inc. — [VRM Public License 1.0](https://vrm.dev/licenses/1.0/), VRM 사양 저장소 샘플. VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc. — VRM Public License 1.0, VRM 사양 저장소 샘플. 모두 저장소에 넣지 않습니다. 받는 법과 SHA-256은 `Tools/fetch_avatars.py`에 있습니다(VRoid 샘플은 로그인이 필요해 사람이 받습니다).
- **웹캠 추적기 모델:** MediaPipe Face Landmarker, Pose Landmarker 모델 묶음. 모델 카드는 Apache 2.0을 적지만 묶음 전체의 재배포 조건이 분명하지 않아 저장소에 넣지 않습니다. 공식 주소에서 `python3 Tools/fetch_webcam_models.py`가 받아 SHA-256으로 확인합니다.
- **글꼴:** Noto Sans KR, [SIL Open Font License 1.1](Assets/VirtualLive/UI/Resources/VirtualLiveUI/Fonts/OFL.txt).

## 환경

- macOS, Apple Silicon
- Unity 6.7(6000.7.0f1)
- Python 3(송신기와 웹캠 추적기. 추적기만 전용 가상 환경에 MediaPipe와 OpenCV를 깝니다)
- OBS Studio(Syphon 클라이언트 소스로 받습니다)
- Photon Fusion 2 SDK와 App ID는 저장소에 없습니다. 데모와 대부분의 테스트는 SDK 없이 돕니다. 역할 세션과 Fusion 테스트에는 아래 절차를 한 번 합니다.
- 맥용 빌드(`Builds/macOS/VirtualLive.app`)에는 빌드한 체크아웃의 App ID가 들어갑니다. 빌드를 저장소에 넣거나 외부(공유 드라이브, 채팅, 릴리스 등)에 올리지 않습니다. `Builds/`는 `.gitignore`에 있습니다.

<details>
<summary>Photon Fusion 2 SDK와 App ID 넣기</summary>

1. Photon에 로그인한 브라우저로 [SDK 다운로드](https://doc.photonengine.com/fusion/current/getting-started/sdk-download)에서 Fusion 2.1.4 `.unitypackage`를 받습니다.
2. 에디터를 닫고 `Tools/import_photon_fusion.sh <받은 .unitypackage>`로 넣습니다.
3. [Photon 대시보드](https://dashboard.photonengine.com/)에서 Fusion 앱을 만들고, 에디터 메뉴 `Tools/Fusion/Realtime Settings`의 `App Id Fusion` 칸에 App ID를 넣습니다. 값은 `Assets/Photon/Fusion/Resources/PhotonAppSettings.asset`에 저장되고, 이 파일은 `.gitignore`에 있어 커밋되지 않습니다.

</details>

패키지 버전, 호환 결과, 빌드와 측정 명령은 [Environment.md](Docs/Environment.md)에 있습니다.

## 더 읽을 거리

- **구조:** 계층, 데이터 흐름, 지켜야 할 불변식은 [ARCHITECTURE.md](Docs/ARCHITECTURE.md)에 있습니다.
- **결정 기록:** 입력 형식, 포즈 패킷, 추적하지 않는 뼈 같은 결정과 버린 대안은 [ADR](Docs/Decisions/README.md)에 있습니다.
- **기록:** 처음 된 순간과 전후 비교 이미지, 시연 영상(M1\~M4 시연, M5 종합 시연, 결함 없는 무대 영상, 망 손상 아래 역할 세션 녹화)은 [Evidence 연대표](Docs/Evidence/README.md)에 있습니다.
- **측정 규약:** 지연 구간, 결함 비교, 흔들림 확인의 정의는 [measurement.md](Docs/Guides/measurement.md)에 있습니다.
- **작업 방식:** 세션마다의 절차와 사람이 개입하는 "멈추는 조건"은 [workflow.md](Docs/Guides/workflow.md)에 있습니다.
