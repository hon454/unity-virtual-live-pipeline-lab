# Unity 버추얼 라이브 파이프라인 실험실

**모션캡처 입력이 끊기고 가려지고 떨려도 무대 화면을 지키는 Unity 6.7 버추얼 라이브 제작 툴입니다.** 녹화 모캡을 실시간 스트림처럼 받아 체형이 다른 VRM 아바타 두 명에 입히고 OBS로 송출합니다. 모캡 장비 없이 녹화 데이터, 웹캠, 맥북 한 대로 만들었습니다.

https://github.com/user-attachments/assets/cb2229a3-2131-4e55-b89d-f8e5facd001f

38초 하이라이트입니다([원본](Docs/Evidence/2026-12-21-readme-media/highlight.mp4)). 두 아바타가 같은 안무를 추는 동안 무대가 받는 입력이 BVH에서 MVN 형식, VMC로 바뀝니다(셋 다 같은 녹화를 보냅니다). 이어서 끊김·가림과 떨림을 넣은 채 클린업(메우기와 떨림 필터)을 껐다 켜 전후를 보입니다. 끝에서는 맥용 빌드의 카메라 디렉터가 컷하고 에디터의 무대가 따라 바뀝니다. 왼쪽이 운영자 콘솔, 오른쪽 위가 무대 송출, 아래 가운데가 디렉터 화면이고 가운데 자막이 장면과 단계를 알립니다.

웹캠 입력과 대기 자세까지 여덟 장면을 이어 찍은 [종합 시연(151초)](https://github.com/user-attachments/assets/9998d211-0223-4a87-bae5-292b84905f38)도 있습니다([원본](Docs/Evidence/2026-12-21-m5-demo/demo.mp4)). 사람 영상을 싣지 않으려고 웹캠 장면은 추적 결과를 랜드마크 선으로만 그렸습니다.

| 새 입력을 붙일 때 | 끊김·가림에서 돌아올 때 | 다른 클라이언트의 디렉터까지 | 키가 21 cm 다른 두 아바타 |
| :---: | :---: | :---: | :---: |
| [입력마다 어댑터 **1개**](#새-입력을-붙이는-데-든-변경) | [튐 **133.6° → 29.7°**/프레임](#클린업-전후-비교) | [지연 평균 **188 ms**, 컷 지연 **90 ms**](#원격-지연과-네트워크-영향) | [방향 오차 평균 **2.2°**](#리타기팅-오차) |
| 클린업부터 송출까지 네 입력이 같은 코드 | 한 프레임에 뼈 방향이 바뀐 최대 각, 클린업 끔 → 켬 | 맥 한 대, Photon 클라우드 경유 | 주요 뼈 9개, 표본 1152개 |

입력 장비가 바뀔 때와, 카메라 디렉터가 Photon 클라우드 건너 다른 클라이언트에 있을 때도 무대 화면을 지키는 방법을 아래 세 절에 적었습니다.

## 실시간 모션 파이프라인

[![입력을 BVH에서 MVN 형식으로 바꿔도 두 아바타가 춤을 잇는 화면](https://github.com/user-attachments/assets/a912b054-6701-433d-bd04-97bca0d4c6e4)](Docs/Evidence/2026-12-21-readme-media/input-switch.gif)

콘솔의 입력 칸이 bvh에서 mvn으로 바뀌어 소스와 포트가 달라져도 두 아바타가 춤을 잇습니다.

[![웹캠으로 찍은 사람의 팔 동작을 두 아바타가 따라 하는 화면](https://github.com/user-attachments/assets/9dc6a145-d9c9-4e06-9aab-c9497e740039)](Docs/Evidence/2026-12-21-readme-webcam/webcam.gif)

웹캠으로 찍은 사람의 상체 움직임도 같은 경로로 두 아바타에 입힙니다. 왼쪽은 추적 결과를 선으로 그린 것이고 오른쪽은 무대입니다. 웹캠이 재지 않는 다리는 대기 자세로 섭니다.

- **입력 넷, 경로 하나:** 장비 대신 송신기(Python 프로세스)가 녹화(BVH)를 실시간처럼 보내고, 같은 녹화를 MVN 실시간 스트림 형식과 VMC 프로토콜로도 보냅니다. 넷째 입력은 웹캠입니다. 입력마다 자기 어댑터 하나를 거쳐 같은 표준 모션 프레임이 되고, 그 뒤 단계는 입력이 무엇인지 모릅니다. Play 중에 운영자 콘솔에서 입력을 바꾸면 마지막 자세에서 섞어 넘어갑니다.
- **재지 않는 뼈는 클린업이 세웁니다:** 입력이 재지 않는 뼈는 표준 프레임에 "추적하지 않음"으로 표시되고, 클린업이 대기 자세로 채웁니다.
- **체형이 다른 두 아바타:** Humanoid 근육 공간을 거쳐 키가 21 cm 다른 두 아바타에 같은 프레임을 입히고, 발 고정이 디딘 발을 바닥에 붙입니다.

<details>
<summary>자세히: 표준 프레임에 담는 것, 재지 않는 뼈의 예</summary>

- 표준 모션 프레임은 Humanoid 뼈 회전, 엉덩이 위치, 시각, 뼈별 신뢰도를 담습니다. 입력마다의 전송 형식과 담는 칸은 [측정 결과 문서의 표](Docs/Measurements.md#새-입력을-붙이는-데-든-변경)에 있습니다.
- 재지 않는 뼈의 예는 웹캠의 다리와 엉덩이, 화면 밖으로 나간 팔, 다리를 재지 않아 identity로 보내는 VMC Performer 역할 도구(VMC로 모션을 보내는 외부 도구)의 다리입니다. 대기 자세는 선 다리와 내린 팔입니다.

</details>

## 모션 보정과 안정성

[![같은 결함 입력을 받은 보정 끈 무대와 켠 무대](https://github.com/user-attachments/assets/9fc4c68c-540c-4e2c-89e1-597e55e35db3)](Docs/Evidence/2026-12-21-readme-media/cleanup.gif)

보정(클린업과 발 고정)을 끈 무대(왼쪽)와 켠 무대(오른쪽)가 같은 결함 입력(끊김, 왼팔 가림, 떨림)의 같은 프레임을 받습니다. 끄면 입력이 돌아오는 순간 자세가 한 프레임에 건너뛰고 관절이 떨립니다. 20초 전체는 [전후 영상](https://github.com/user-attachments/assets/5476cd90-6efa-4cc5-be0d-e3555fb9a484)에 있습니다([원본](Docs/Evidence/2026-12-17-readme-demo/correction.mp4)).

- **결함을 일부러 넣습니다:** 송신기가 시드를 고정해 끊김, 관절 묶음 가림, 관절 회전 떨림을 넣습니다. 그래서 같은 결함 입력으로 클린업 전후를 비교합니다.
- **클린업이 버팁니다:** 끊기거나 가려진 동안 마지막 자세로 메우고 돌아올 때 0.3초에 걸쳐 섞으며, 떨림은 관절마다 One Euro filter로 줄입니다. 깨진 패킷과 NaN이 들어와도 예외 없이 마지막 자세를 지킵니다.
- **조건과 재현 방법이 붙은 측정:** 복귀 튐, 떨림, 리타기팅 오차, 디렉터 화면까지의 지연을 재고, 값마다 조건과 재현 방법을 남겼습니다(아래 ["측정 결과"](#측정-결과)). 역할 세션은 망에 지연과 패킷 잃음을 걸어 버티는 정도를 쟀습니다. 필터 지연으로 원본과의 자세 오차 평균이 3.71°에서 8.01°로 늘어난 대가도 같은 자리에 적었습니다.

## 라이브 운영 도구

[![맥용 빌드의 디렉터가 컷하면 오퍼레이터의 무대 송출이 따라 바뀌는 화면](https://github.com/user-attachments/assets/debf48a0-047f-46c9-80f6-d3787e9bf744)](Docs/Evidence/2026-12-21-readme-media/director-cut.gif)

위는 오퍼레이터의 무대 송출, 아래 왼쪽은 디렉터 앱, 아래 오른쪽은 역할 상자(역할, 세션 상태, 컷 지연을 보이는 칸)입니다. 디렉터가 `LowAngle`과 `Wide`로 컷합니다.

- **운영자 콘솔:** Play 중에 입력, 카메라 구도, 클린업 스위치, 송신기의 결함을 바꾸고 입력 상태와 지연을 봅니다. 입력 전환과 클린업·보정 스위치는 섞어 넘어가 무대가 튀지 않고, 카메라는 컷합니다.
- **역할 세션:** 운영자 콘솔을 쓰는 에디터 쪽이 모션 오퍼레이터입니다. 오퍼레이터가 입힌 자세를 Photon Fusion 2 Shared 모드로 맥용 빌드의 카메라 디렉터에게 보냅니다. 디렉터는 지터 버퍼로 고르게 편 자세를 같은 클린업, 리타기팅, 무대에 넣고, 디렉터가 컷하면 오퍼레이터의 송출 화면이 따라 바뀝니다.
- **무대와 송출:** 툰 캐릭터 기준 조명을 두고 아바타를 Unity Toon Shader로 그립니다. 무대 카메라의 화면은 Syphon으로 OBS에 보내고, 화면 구석에 입력 수신부터 렌더 끝까지의 지연을 보입니다. 입힌 자세를 VMC로 내보낼 수도 있습니다.
- **명령 하나로 뜨는 데모:** `python3 Tools/run_demo.py` 하나로 송신기와 무대가 함께 뜹니다(아래 ["실행 방법"](#실행-방법)).

<details>
<summary>자세히: 콘솔의 스위치, 무대를 만드는 법, VMC 출력</summary>

- 콘솔에서는 Play 중에 입력을 고르고, 구도를 컷하고(키 1·2·3), 메우기·떨림 필터·발 고정·대기 자세를 켜고 끄고, 실행 중인 송신기의 결함을 켜고 끕니다.
- 무대는 바닥, 툰 캐릭터 기준 조명, 포스트 프로세싱, 카메라 구도 셋을 런타임에 코드로 만들고, VRM 재질을 불러올 때 Unity Toon Shader로 바꿉니다.
- VMC 출력을 켜면 VMC Marionette 역할 도구(VMC로 모션을 받는 외부 도구)의 아바타가 무대의 춤을 따라 춥니다.

</details>

## 시스템 아키텍처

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

- **입력의 경계:** 장비마다의 뼈 이름, 좌표계, 패킷 형식은 그 어댑터 파일 안에만 있습니다.
- **처리 순서:** 클린업과 리타기팅이 `Update`에서 컨트롤 리그를 움직이고, UniVRM이 `LateUpdate`에서 실제 뼈를 확정한 뒤 발 고정이 그 뼈를 고치고 무대 카메라와 송출이 따릅니다. 순서는 `DefaultExecutionOrder`로 고정했습니다.
- **역할 세션:** 오퍼레이터는 입힌 프레임을 포즈 패킷 하나(모든 뼈와 얼굴, 388바이트)로 비신뢰 RPC에 싣고, 잃으면 두 화면의 구도가 달라지는 컷은 신뢰 RPC에 싣습니다. 디렉터의 원격 입력도 `IMotionSource`라 그 뒤 단계는 오퍼레이터와 같습니다.

계층, 어셈블리 참조, 실행 순서 값, 지켜야 할 불변식은 [ARCHITECTURE.md](Docs/ARCHITECTURE.md)에 있습니다.

## 측정 결과

측정 조건과 재현 방법은 [측정 결과 문서](Docs/Measurements.md)에 있습니다.

### 새 입력을 붙이는 데 든 변경

| 입력 | 전송 | 붙일 때 더한 것 |
| --- | --- | --- |
| 녹화(BVH) | UDP joint stream | 첫 입력(기준) |
| MVN 형식 | UDP MVN 실시간 스트림 | 어댑터만 |
| VMC | OSC 1.0 over UDP | 어댑터만 |
| 웹캠 | UDP webcam stream | 어댑터만(표준 프레임은 주석만 수정) |

녹화 다음의 세 입력은 어댑터 하나씩만 더해 붙였고, 그때 클린업, 리타기팅, 무대는 고치지 않았습니다. 다만 그 전에 BVH 어댑터의 UDP 수신 코드를 공통으로 떼어 냈고, 그 뒤에 웹캠 얼굴을 두 아바타의 표정으로 옮기는 무대 코드와, 어느 입력에나 똑같이 걸리는 규칙 넷(신뢰도 문턱, 아바타 어깨 너비에 맞춘 손 위치, 입력 전환 섞기, 추적하지 않는 뼈 처리)을 더했습니다.

### 리타기팅 오차

두 아바타의 뼈 방향은 원본 모션과 평균 2.2°, 최대 11.4° 차이 납니다.

### 클린업 전후 비교

| 끊김·가림·떨림을 섞은 입력 | 클린업 끔 | 클린업 켬 | 결함 없는 원본 |
| --- | ---: | ---: | ---: |
| 복귀 뒤 최대 튐(°/프레임) | 133.6 | **29.7** | 39.6 |
| 떨림 RMS(°/s²) | 8308 | **3460** | 3239 |
| 원본과의 자세 오차 평균(°) | 3.71 | 8.01 | - |

튐과 떨림이 줄어든 대신, 필터 지연으로 원본과의 자세 오차는 늘었습니다.

### 원격 지연과 네트워크 영향

| 프리셋 | 건 흔들림(한 방향) | 원격 지연 평균(ms) | 최대(ms) | 멈춘 프레임 |
| --- | --- | ---: | ---: | ---: |
| none | 0 ms ±0 ms, 잃음 0% | 188.3 | 214.7 | 9 |
| lan | 20 ms ±5 ms, 잃음 0% | 187.4 | 217.6 | 0 |
| wifi | 50 ms ±20 ms, 잃음 1% | 219.1 | 239.7 | 15 |
| bad | 150 ms ±50 ms, 잃음 5% | 290.7 | 310.0 | 25 |

네트워크 흔들림이 없을 때 디렉터 화면은 오퍼레이터가 받은 프레임보다 평균 188.3 ms 늦고, 컷은 평균 90.0 ms 만에 송출 화면에 반영됩니다. 맥 한 대에서 두 클라이언트를 Photon 클라우드로 이어 쟀습니다.

## 범위와 한계

포즈 인식 모델 학습, 무대 모델링과 유료 에셋, 웹캠 전신 추적, 기능만 많은 UI는 만들지 않습니다. 무대는 기본 도형으로 두고, 시각 품질은 조명, 포스트 프로세싱, 카메라 구도에 정해진 시간만 씁니다. 캐릭터 화면 품질만 그 예외로 따로 시간을 들입니다.

확인한 조건의 한계는 이렇습니다.

- **실제 모캡 장비로 검증하지 않았습니다.** MVN 형식과 VMC 입력은 같은 녹화를 그 형식으로 바꿔 보내는 직접 만든 송신기로 확인했습니다. MVN 형식은 명세에 기준 자세의 정면이 없어 송신기와 같은 축 가정을 씁니다([ARCHITECTURE.md](Docs/ARCHITECTURE.md) "MVN 어댑터"). VMC만 기존 도구 하나와 두 방향으로 주고받아 회전 축과 좌우가 맞는 것을 봤습니다([기록](Docs/Evidence/2026-12-18-vmc-tool/README.md)).
- **역할 세션은 맥 한 대에서 돌렸습니다.** 에디터와 맥용 빌드 두 클라이언트가 같은 맥에서 Photon 클라우드를 거쳐 만났습니다. 두 프로세스와 에디터의 부하가 섞이고, 망의 지연과 잃음은 도구로 건 것입니다.
- **웹캠은 상체와 얼굴만 잽니다.** 다리와 엉덩이는 대기 자세로 채웁니다.

## 개발 방식

**사람이 방향과 판단을 맡고, 구현과 검증은 역할을 나눈 AI 에이전트들이 하는 에이전틱 워크플로우로 만들었습니다.** 만든 에이전트가 자기 결과를 판정하지 않도록, 독립된 검증 에이전트가 테스트를 다시 돌려 통과시킨 변경만 합칩니다. 사람은 미리 정해 둔 "멈추는 조건"에서만 개입합니다([작업 흐름](Docs/Guides/workflow.md)).

[![에이전트들이 일하는 동안 진행판의 이슈가 채워지는 타임랩스](https://github.com/user-attachments/assets/27a9c277-b7f2-468b-98b9-e4f71f0e2a02)](Docs/Evidence/2026-12-21-readme-media/board-timelapse.gif)

조정 에이전트가 관리하는 진행판입니다. 실제 수정 이력을 타임랩스로 다시 그렸습니다.

| 사람 | 에이전트 |
| --- | --- |
| 목표와 완료 기준 정하기 | **조정:** 이슈를 골라 구현·검증 에이전트를 시작하고, 통과한 변경을 병합 |
| 설계 결정 승인 | **구현:** 이슈 하나를 브랜치에서 테스트와 함께 구현 |
| 시각 다듬기와 에셋의 최종 선택 | **검증:** 코드를 고치지 않고 테스트를 다시 돌려 완료 기준마다 판정 |
| 직접 돌려 보는 플레이테스트 | **구조 검토:** 변경 전체를 읽고 불변식, 계층 경계, 중복을 검토 |

## 개발 로그

| 마일스톤 | 한 줄 | 글 |
| --- | --- | --- |
| M1 | 녹화 안무를 실시간처럼 받아 두 아바타가 같은 프레임에 추고 OBS로 나가기까지 | [M1 개발 로그](Docs/DevLog/M1.md) |
| M2 | 송신기가 넣은 끊김·가림·떨림을 클린업과 발 고정으로 버티고, 운영자 콘솔에서 켜고 끄기까지 | [M2 개발 로그](Docs/DevLog/M2.md) |
| M3 | 툰 주광, Unity Toon Shader, 캐릭터·세트 조명 나누기로 얼굴과 흰 옷이 제 색으로 보이기까지 | [M3 개발 로그](Docs/DevLog/M3.md) |
| M4 | MVN 형식, VMC, 웹캠을 어댑터 하나씩으로 붙이고, 맥용 빌드의 카메라 디렉터가 Photon 세션으로 같은 무대를 보고 컷하기까지 | [M4 개발 로그](Docs/DevLog/M4.md) |
| M5 | 재지 않는 뼈를 표준 프레임에 표시하고, README를 다시 짜 종합 시연으로 열기까지 | [M5 개발 로그](Docs/DevLog/M5.md) |

## 개발 환경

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

## 실행 방법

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
| `--role-session` | 에디터를 오퍼레이터로, 맥용 빌드를 디렉터로 같은 Photon 세션에 띄웁니다(`--session`으로 이름, 없으면 실행마다 새로). Photon SDK와 App ID(위 "개발 환경")와 빌드가 필요하고, 빌드가 없으면 빌드 명령을 알려 주고 멈춥니다 |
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

## 관련 문서

- **구조:** 계층, 데이터 흐름, 지켜야 할 불변식은 [ARCHITECTURE.md](Docs/ARCHITECTURE.md)에 있습니다.
- **결정 기록:** 입력 형식, 포즈 패킷, 추적하지 않는 뼈 같은 결정과 버린 대안은 [결정 기록](Docs/Decisions/README.md)에 있습니다.
- **기록:** 처음 된 순간과 전후 비교 이미지, 시연 영상(단계별 시연, 종합 시연, 결함 없는 무대 영상, 망 손상 아래 역할 세션 녹화)은 [Evidence 연대표](Docs/Evidence/README.md)에 있습니다.
- **측정:** 값마다의 조건과 재현 방법은 [측정 결과](Docs/Measurements.md)에, 지연 구간, 결함 비교, 흔들림 확인의 정의는 [measurement.md](Docs/Guides/measurement.md)에 있습니다.
- **작업 방식:** 세션마다의 절차와 사람이 개입하는 "멈추는 조건"은 [workflow.md](Docs/Guides/workflow.md)에 있습니다.

## 출처와 라이선스

이 저장소의 코드는 [MIT](LICENSE)입니다. 아래 데이터와 에셋은 예외이며 각자의 라이선스를 따릅니다. 전체 목록과 저장소에 넣는지 여부는 [Docs/Assets.md](Docs/Assets.md)에 있습니다.

- **모션 데이터:** [Bandai-Namco-Research-Motiondataset](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) © 2022 Bandai Namco Research Inc., [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). 춤 클립 두 개를 [MotionData/](MotionData/BandaiNamco/README.md)에 그대로 넣었습니다. 그 클립에서 만든 테스트 고정값(`Assets/Tests/EditMode/Fixtures/`의 `joint_stream_v1_*.bytes`, `Assets/Tests/PlayMode/Fixtures/`의 `retarget_short_clip*`)도 같은 CC BY-NC 4.0입니다. 비상업 용도로만 씁니다.
- **아바타:** 무대의 VRoid AvatarSample_A, AvatarSample_C — VRoid Project, [VRoid 샘플 모델 이용 조건](https://vroid.pixiv.help/hc/ja/articles/4402394424089). 초기 기록과 시연 영상의 Seed-san © VirtualCast, Inc. — [VRM Public License 1.0](https://vrm.dev/licenses/1.0/), VRM 사양 저장소 샘플. VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc. — VRM Public License 1.0, VRM 사양 저장소 샘플. 모두 저장소에 넣지 않습니다. 받는 법과 SHA-256은 `Tools/fetch_avatars.py`에 있습니다(VRoid 샘플은 로그인이 필요해 사람이 받습니다).
- **웹캠 추적기 모델:** MediaPipe Face Landmarker, Pose Landmarker 모델 묶음. 모델 카드는 Apache 2.0을 적지만 묶음 전체의 재배포 조건이 분명하지 않아 저장소에 넣지 않습니다. 공식 주소에서 `python3 Tools/fetch_webcam_models.py`가 받아 SHA-256으로 확인합니다.
- **글꼴:** Noto Sans KR, [SIL Open Font License 1.1](Assets/VirtualLive/UI/Resources/VirtualLiveUI/Fonts/OFL.txt).
