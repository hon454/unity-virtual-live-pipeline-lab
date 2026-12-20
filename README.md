# Unity 버추얼 라이브 파이프라인 실험실

녹화된 댄스 모션캡처를 실시간 스트림처럼 받아, 체형이 다른 VRM 아바타 두 명에게 같은 프레임으로 입히고, Syphon으로 OBS에 송출하는 Unity 6.7 제작 툴이다. 풀려는 문제는 하나다. 입력이 끊기고 가려지고 떨리거나, 입력 장비가 바뀌거나, 다른 기기의 카메라 디렉터와 망을 사이에 두어도 무대 화면을 어떻게 지키는가. 모션캡처 장비 없이 녹화 데이터, 웹캠, 맥북 한 대로 만들었다. 명령 하나(`python3 Tools/run_demo.py`, 아래 "직접 돌려 보기")로 무대가 뜬다.

https://github.com/user-attachments/assets/9998d211-0223-4a87-bae5-292b84905f38

종합 시연(151초, 원본은 [Docs/Evidence/2026-12-21-m5-demo/demo.mp4](Docs/Evidence/2026-12-21-m5-demo/demo.mp4)). 두 아바타가 같은 안무를 추는 동안 입력이 BVH, MVN 형식, VMC, 웹캠으로 바뀌고, 끊김·가림과 떨림을 넣은 채 메우기와 떨림 필터를 껐다 켜 전후를 보이고, 대기 자세를 거쳐, 맥용 빌드의 카메라 디렉터가 컷하면 에디터 무대가 따라 바뀐다. 왼쪽은 운영자 콘솔, 오른쪽 위는 무대 송출, 아래 가운데는 디렉터 화면이고, 가운데 자막이 장면과 단계를 알린다. 웹캠 장면의 추적 결과는 랜드마크 선으로만 그렸다.

https://github.com/user-attachments/assets/5476cd90-6efa-4cc5-be0d-e3555fb9a484

보정을 끈 무대(왼쪽)와 켠 무대(오른쪽)가 같은 결함 입력(끊김, 왼팔 가림, 떨림)의 같은 프레임을 받는다. 끄면 입력이 돌아오는 순간 자세가 한 프레임에 건너뛰고 관절이 떨린다. 켜면 0.3초에 걸쳐 섞여 넘어가고 떨림이 줄어든다.

## 되는 것

- **입력 넷, 경로 하나:** 녹화 BVH, MVN 형식, VMC 프로토콜, 웹캠이 각자 어댑터 하나를 거쳐 같은 표준 모션 프레임(Humanoid 뼈 회전, 엉덩이 위치, 시각, 뼈별 신뢰도)이 된다. 그 뒤 단계는 입력이 무엇인지 모른다. Play 중에 운영자 콘솔에서 입력을 바꾸면 마지막 자세에서 섞어 넘어간다.
- **재지 않는 뼈는 클린업이 세운다:** 입력이 재지 않는 뼈(웹캠의 다리와 엉덩이, 화면 밖으로 나간 팔, 다리를 재지 않아 identity로 보내는 VMC Performer 역할 도구의 다리)는 표준 프레임에 "추적하지 않음"으로 표시되고, 클린업이 대기 자세(선 다리, 내린 팔)로 채운다([ADR-0005](Docs/Decisions/0005-untracked-bones.md)).
- **결함을 넣고 버틴다:** 송신기가 시드를 고정해 끊김, 관절 묶음 가림, 관절 회전 떨림을 넣는다. 클린업이 끊기거나 가려진 동안 마지막 자세로 메우고 돌아올 때 0.3초에 걸쳐 섞으며, 떨림은 관절마다 One Euro filter로 줄인다. 깨진 패킷과 NaN이 들어와도 예외 없이 마지막 자세를 지킨다.
- **체형이 다른 두 아바타:** Humanoid 근육 공간을 거쳐 키가 21 cm 다른 두 아바타에 같은 프레임을 입히고, 발 고정이 디딘 발을 바닥에 붙인다.
- **무대와 송출:** 바닥, 툰 캐릭터 기준 조명, 포스트 프로세싱, 카메라 구도 셋을 런타임에 코드로 만들고, VRM 재질을 불러올 때 Unity Toon Shader로 바꾼다. 무대 카메라를 Syphon으로 OBS에 보내고 화면 구석에 입력 수신부터 렌더 끝까지의 지연을 보인다. 입힌 자세를 VMC로 내보내 VMC Marionette 역할 도구의 아바타를 따라 추게 할 수도 있다.
- **운영자 콘솔:** Play 중에 입력을 고르고, 구도를 컷하고(키 1·2·3), 메우기·떨림 필터·발 고정·대기 자세를 켜고 끄고, 실행 중인 송신기의 결함을 켜고 끄며, 입력 상태와 지연을 본다. 어느 스위치든 섞어 넘어가 무대가 튀지 않는다.
- **역할 세션:** 에디터의 모션 오퍼레이터가 입힌 자세를 Photon Fusion 2 Shared 모드로 맥용 빌드의 카메라 디렉터에게 보낸다. 디렉터는 지터 버퍼로 고르게 편 자세를 같은 클린업, 리타기팅, 무대에 넣고, 디렉터가 컷하면 오퍼레이터의 송출 화면이 따라 바뀐다. 망에 지연과 잃음을 걸어 버티는 정도를 쟀다(아래 "잰 것").

## 직접 돌려 보기

```bash
python3 Tools/run_demo.py
```

BVH 송신기를 백그라운드로 켜고, 이 프로젝트를 연 Unity 에디터(없으면 새로 연다)에서 데모 장면을 열어 Play 모드로 들어간다. Ctrl+C로 끝내면 송신기와 Play 모드도 함께 멈춘다. 아바타 파일이 없으면 받는 명령을 알려 주고 멈춘다(`python3 Tools/fetch_avatars.py`, VRoid 샘플은 로그인이 필요해 사람이 받는다). 데모에는 Photon SDK가 필요 없다.

| 붙이는 옵션 | 하는 일 |
| --- | --- |
| `--input mvn`, `--input vmc` | 같은 클립을 MVN 실시간 스트림 형식(UDP 9763)이나 VMC 프로토콜(OSC over UDP 39539)로 보내고 무대도 그 형식을 받는다. 결함은 BVH처럼 콘솔의 결함 칸으로 켜고 끈다 |
| `--inputs bvh,vmc` | 송신기 여럿을 함께 띄우고, Play 중에 콘솔의 입력 버튼으로 바꾼다 |
| `--input webcam` | 송신기 대신 웹캠 추적기(UDP 39700)를 띄워 두 아바타가 사람의 상체와 얼굴을 따라 한다(`--camera`로 카메라 번호). 처음 한 번 가상 환경과 모델을 준비한다(아래) |
| `--role-session` | 에디터를 오퍼레이터로, 맥용 빌드를 디렉터로 같은 Photon 세션에 띄운다(`--session`으로 이름, 없으면 실행마다 새로). Photon SDK와 App ID(아래 "환경")와 빌드가 필요하고, 빌드가 없으면 빌드 명령을 알려 주고 멈춘다 |
| `--receive-impairment wifi` | 역할 세션에서 디렉터가 받은 포즈에 지연·흔들림·잃음을 흉내 낸다(`none`, `lan`, `wifi`, `bad`). 실제 UDP에 거는 것은 `sudo python3 Tools/net_impair.py on wifi`(거둘 때 `off`)다 |

웹캠 추적기 준비:

```bash
python3 -m venv Tools/webcam/.venv
Tools/webcam/.venv/bin/pip install -r Tools/webcam/requirements.txt
python3 Tools/fetch_webcam_models.py
```

카메라가 없거나 권한이 없어 추적기가 멈추면 그 이유를 한 줄로 찍고 끝난다. 나머지 옵션은 `python3 Tools/run_demo.py --help`에 있다.

## 개발 로그

| 마일스톤 | 한 줄 | 글 |
| --- | --- | --- |
| M1 | 녹화 안무를 실시간처럼 받아 두 아바타가 같은 프레임에 추고 OBS로 나가기까지 | [M1 개발 로그](Docs/DevLog/M1.md) |
| M2 | 송신기가 넣은 끊김·가림·떨림을 클린업과 발 고정으로 버티고, 운영자 콘솔에서 켜고 끄기까지 | [M2 개발 로그](Docs/DevLog/M2.md) |
| M3 | 툰 주광, Unity Toon Shader, 캐릭터·세트 조명 나누기로 얼굴과 흰 옷이 제 색으로 보이기까지 | [M3 개발 로그](Docs/DevLog/M3.md) |
| M4 | MVN 형식, VMC, 웹캠을 어댑터 하나씩으로 붙이고, 맥용 빌드의 카메라 디렉터가 Photon 세션으로 같은 무대를 보고 컷하기까지 | [M4 개발 로그](Docs/DevLog/M4.md) |
| M5 | 재지 않는 뼈를 표준 프레임에 표시하고, README를 다시 짜 종합 시연으로 열기까지 | [M5 개발 로그](Docs/DevLog/M5.md) |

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

모든 상자와 선은 만든 것이다. 만들지 않은 것이 생기면 회색 점선으로 그린다.

- **입력의 경계:** 장비마다의 뼈 이름, 좌표계, 패킷 형식은 그 어댑터 파일 안에만 있다. 송신기와 무대 사이의 형식은 [ADR-0001](Docs/Decisions/0001-motion-input-wire-format.md)에 있다.
- **처리 순서:** 클린업과 리타기팅이 `Update`에서 컨트롤 리그를 움직이고, UniVRM이 `LateUpdate`에서 실제 뼈를 확정한 뒤 발 고정이 그 뼈를 고치고 무대 카메라와 송출이 따른다. 순서는 `DefaultExecutionOrder`로 고정했다.
- **역할 세션:** 오퍼레이터는 입힌 프레임을 포즈 패킷 하나(모든 뼈와 얼굴, 388바이트)로 비신뢰 RPC에 싣고, 잃으면 두 화면의 구도가 달라지는 컷은 신뢰 RPC에 싣는다. 디렉터의 원격 입력도 `IMotionSource`라 그 뒤 단계는 오퍼레이터와 같다. 패킷 형식은 [ADR-0004](Docs/Decisions/0004-pose-packet.md)에 있다.

계층, 어셈블리 참조, 실행 순서 값, 지켜야 할 불변식은 [ARCHITECTURE.md](Docs/ARCHITECTURE.md)에 있다.

네 입력은 같은 경로로 들어온다. "공통 코드 변경"은 그 어댑터를 붙인 PR에서 표준 프레임, 공통 UDP 수신, 다른 어댑터, 클린업, 리타기팅, 무대 파일의 바뀐 줄을 센 것이다.

| 입력 | 전송 | 담는 칸 | 어댑터 | 공통 코드 변경 |
| --- | --- | --- | --- | --- |
| 녹화(BVH) | UDP joint stream, 39600 | 몸(뼈 회전, 엉덩이 위치), 신뢰도(가린 관절만 0) | [`BvhUdpMotionSource.cs`](Assets/VirtualLive/Input/Bvh/BvhUdpMotionSource.cs) | 0줄(PR #43) |
| MVN 형식 | UDP MVN 실시간 스트림, 9763 | 몸, 신뢰도(빠진 분절 0) | [`MvnUdpMotionSource.cs`](Assets/VirtualLive/Input/Mvn/MvnUdpMotionSource.cs) | 0줄(PR #156) |
| VMC | OSC 1.0 over UDP, 39539 | 몸, 신뢰도(0.1초 안에 받은 뼈 1). 정확히 identity로 오는 다리는 추적하지 않음 | [`VmcUdpMotionSource.cs`](Assets/VirtualLive/Input/Vmc/VmcUdpMotionSource.cs) | 0줄(PR #164) |
| 웹캠 | UDP webcam stream 버전 2, 39700 | 상체, 얼굴(블렌드셰이프 52개, 머리 회전, 시선), 신뢰도. 팔의 화면 안 방향은 몸 점의 이미지 좌표로, 깊이는 세계 좌표로 잡는다. 다리, 엉덩이, 화면 밖 팔은 추적하지 않음 | [`WebcamUdpMotionSource.cs`](Assets/VirtualLive/Input/Webcam/WebcamUdpMotionSource.cs) | 코드 0줄(PR #175. 표준 프레임의 얼굴 칸 주석만 +4 −3줄) |

어댑터를 붙인 뒤 웹캠을 쓸 만하게 만들면서 공통 코드가 바뀐 것은 모두 어느 입력에나 같이 걸리는 규칙이다: 신뢰도 문턱(PR #179), 아바타 어깨 너비에 맞춘 손 위치(PR #232), 입력 전환 섞기(PR #235), 추적하지 않는 뼈([ADR-0005](Docs/Decisions/0005-untracked-bones.md)). 넷 다 입력 이름으로 갈리지 않는다.

## 잰 것

대표 값만 둔다. 측정 규약은 [measurement.md](Docs/Guides/measurement.md)에, 표 전체는 각 항목의 링크에 있다.

### 리타기팅 방향 오차

- **결과:** 평균 2.2°, 최대 11.4°(AvatarSample_A의 엉덩이→목).
- **조건:** 짧은 춤 클립(`dataset-1_dance-short_normal_001.bvh`) 64프레임(1초마다), 무대의 두 아바타, 주요 뼈 9개(엉덩이→목, 위·아래팔, 허벅지, 정강이)의 방향을 BVH 원본 관절 위치로 계산한 방향과 비교했다. 표본 1152개, 손 위치 보정은 끄고 쟀다.
- **재현:** PlayMode 테스트 `RetargetTests.Retarget_RecordedClip_BothStageAvatarsFollowSourceBoneDirections`. 아바타를 바꾸기 전 값과 경위는 [M2 개발 로그](Docs/DevLog/M2.md) "잰 것"에 있다.

### 클린업 전후, 섞인 결함

- **결과:** 끊김·가림에서 돌아온 뒤 0.5초 안의 최대 튐이 133.6°/프레임에서 29.7°로 줄었다(같은 틱 원본 39.6°). 떨림 RMS는 8308에서 3460 °/s²로 줄었다(원본 3239). 대신 필터 지연으로 원본과의 자세 오차 평균이 3.71°에서 8.01°로 늘었다. 클린업이 받은 프레임을 입히기까지 더하는 시간은 실시간 측정에서 보이지 않았다([지연 표](Docs/Evidence/2026-12-16-cleanup-compare/latency.md)).
- **조건:** 짧은 춤 클립 송신기 출력 26.7초(시퀀스 2450\~3249)에 시드 24의 끊김(1초)·왼팔 가림(1.5초)·떨림(RMS 3°, 2초)을 넣고, 클린업 끔과 메우기+One Euro filter 기본값(1 Hz, β 0.01)을 프레임 단위로 재생해 비교했다. 두 아바타의 주요 뼈 9개, 발 고정 끔.
- **재현:** `python3 Tools/compare_cleanup.py`, 실행 라벨 `78-cleanup-compare-1`. 결함과 설정마다의 [비교 표](Docs/Evidence/2026-12-16-cleanup-compare/results.md)와 차트는 [M2 개발 로그](Docs/DevLog/M2.md) "잰 것"에 있다.

### 역할 세션 원격 지연과 네트워크 흔들림

| 프리셋 | 건 흔들림(한 방향) | 원격 지연 평균(ms) | 최대(ms) | 멈춘 프레임 |
| --- | --- | ---: | ---: | ---: |
| none | 0 ms ±0 ms, 잃음 0% | 188.3 | 214.7 | 9 |
| lan | 20 ms ±5 ms, 잃음 0% | 187.4 | 217.6 | 0 |
| wifi | 50 ms ±20 ms, 잃음 1% | 219.1 | 239.7 | 15 |
| bad | 150 ms ±50 ms, 잃음 5% | 290.7 | 310.0 | 25 |

- **결과:** 흔들림이 없을 때 디렉터 화면은 오퍼레이터가 받은 프레임보다 평균 188.3 ms 늦다. bad에서는 290.7 ms로 늘고 입력이 멈춘 프레임이 약 29초에 25개다. 컷 지연(디렉터의 컷 → 오퍼레이터 송출 화면)은 흔들림 없이 평균 90.0 ms, 최대 96.3 ms다.
- **조건:** 2026-12-17, 맥 한 대(arm64, macOS 27.2.1)에서 에디터 Play가 오퍼레이터, 맥용 빌드가 디렉터로 Photon 클라우드의 Shared 세션 하나에 붙었다. 입력은 BVH 녹화다. 원격 지연은 오퍼레이터의 수신(t1)부터 디렉터 화면의 렌더 끝(t4)까지다. `Tools/net_impair.py`가 이 맥에서 나가는 Photon UDP에만 흔들림을 걸어 포즈는 한 번 흔들린다. 프리셋마다 약 30초, 재생 지연은 자동(66.7 ms)이다. 같은 맥이라 두 프로세스와 에디터의 부하가 섞인다.
- **재현:** `python3 Tools/run_demo.py --role-session --inputs bvh,vmc`로 두 클라이언트를 띄우고, 프리셋마다 `sudo python3 Tools/net_impair.py on <프리셋>`을 건 뒤(끝나면 `off`) `python3 Tools/net_check_table.py --label <실행 라벨>`로 표를 만든다. 실행 라벨 `m4-net-check-1`. 받음·늦음·잃음 열까지 담은 표와 조건은 [이슈 #189의 결과 댓글](https://github.com/hon454/unity-virtual-live-pipeline-lab/issues/189#issuecomment-7808720435)과 [M4 개발 로그](Docs/DevLog/M4.md) "잰 것"에 있다.

## 범위

포즈 인식 모델 학습, 무대 모델링과 유료 에셋, 웹캠 전신 추적, 기능만 많은 UI는 만들지 않는다. 무대는 기본 도형으로 두고, 시각 품질은 조명, 포스트 프로세싱, 카메라 구도에 정해진 시간만 쓴다. 캐릭터 화면 품질만 그 예외로 따로 시간을 들인다([ADR-0003](Docs/Decisions/0003-character-quality-milestone.md), [ADR-0002](Docs/Decisions/0002-visual-quality-budget.md)를 대체).

## 출처와 라이선스

이 저장소의 코드는 [MIT](LICENSE)다. 아래 데이터와 에셋은 예외이며 각자의 라이선스를 따른다. 전체 목록과 저장소에 넣는지 여부는 [Docs/Assets.md](Docs/Assets.md)에 있다.

- **모션 데이터:** [Bandai-Namco-Research-Motiondataset](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) © 2022 Bandai Namco Research Inc., [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). 춤 클립 두 개를 [MotionData/](MotionData/BandaiNamco/README.md)에 그대로 넣었다. 그 클립에서 만든 테스트 고정값(`Assets/Tests/EditMode/Fixtures/`의 `joint_stream_v1_*.bytes`, `Assets/Tests/PlayMode/Fixtures/`의 `retarget_short_clip*`)도 같은 CC BY-NC 4.0이다. 비상업 포트폴리오에만 쓴다.
- **아바타:** 무대의 VRoid AvatarSample_A, AvatarSample_C — VRoid Project, [VRoid 샘플 모델 이용 조건](https://vroid.pixiv.help/hc/ja/articles/4402394424089). M1 기록과 시연 영상의 Seed-san © VirtualCast, Inc. — [VRM Public License 1.0](https://vrm.dev/licenses/1.0/), VRM 사양 저장소 샘플. VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc. — VRM Public License 1.0, VRM 사양 저장소 샘플. 모두 저장소에 넣지 않는다. 받는 법과 SHA-256은 `Tools/fetch_avatars.py`에 있다(VRoid 샘플은 로그인이 필요해 사람이 받는다).
- **웹캠 추적기 모델:** MediaPipe Face Landmarker, Pose Landmarker 모델 묶음. 모델 카드는 Apache 2.0을 적지만 묶음 전체의 재배포 조건이 분명하지 않아 저장소에 넣지 않는다. 공식 주소에서 `python3 Tools/fetch_webcam_models.py`가 받아 SHA-256으로 확인한다.
- **글꼴:** Noto Sans KR, [SIL Open Font License 1.1](Assets/VirtualLive/UI/Resources/VirtualLiveUI/Fonts/OFL.txt).

## 환경

- macOS, Apple Silicon
- Unity 6.7(6000.7.0f1)
- Python 3(송신기와 웹캠 추적기. 추적기만 전용 가상 환경에 MediaPipe와 OpenCV를 깐다)
- OBS Studio(Syphon 클라이언트 소스로 받는다)
- Photon Fusion 2 SDK와 App ID는 저장소에 없다. 데모와 대부분의 테스트는 SDK 없이 돈다. 역할 세션과 Fusion 테스트에는 아래를 한 번 한다.
  1. Photon에 로그인한 브라우저로 [SDK 다운로드](https://doc.photonengine.com/fusion/current/getting-started/sdk-download)에서 Fusion 2.1.4 `.unitypackage`를 받는다.
  2. 에디터를 닫고 `Tools/import_photon_fusion.sh <받은 .unitypackage>`로 넣는다.
  3. [Photon 대시보드](https://dashboard.photonengine.com/)에서 Fusion 앱을 만들고, 에디터 메뉴 `Tools/Fusion/Realtime Settings`의 `App Id Fusion` 칸에 App ID를 넣는다. 값은 `Assets/Photon/Fusion/Resources/PhotonAppSettings.asset`에 저장되고, 이 파일은 `.gitignore`에 있어 커밋되지 않는다.
- 맥용 빌드(`Builds/macOS/VirtualLive.app`)에는 빌드한 체크아웃의 App ID가 들어간다. 빌드를 저장소에 넣거나 외부(공유 드라이브, 채팅, 릴리스 등)에 올리지 않는다. `Builds/`는 `.gitignore`에 있다.

패키지 버전, 호환 결과, 빌드와 측정 명령은 [Environment.md](Docs/Environment.md)에 있다.

## 더 읽을 거리

- **구조:** 계층, 데이터 흐름, 지켜야 할 불변식은 [ARCHITECTURE.md](Docs/ARCHITECTURE.md)에 있다.
- **결정 기록:** 입력 형식, 포즈 패킷, 추적하지 않는 뼈 같은 결정과 버린 대안은 [ADR](Docs/Decisions/README.md)에 있다.
- **기록:** 처음 된 순간과 전후 비교 이미지, 시연 영상(M1\~M4 시연, M5 종합 시연, 결함 없는 무대 영상, 망 손상 아래 역할 세션 녹화)은 [Evidence 연대표](Docs/Evidence/README.md)에 있다.
- **측정 규약:** 지연 구간, 결함 비교, 흔들림 확인의 정의는 [measurement.md](Docs/Guides/measurement.md)에 있다.
- **작업 방식:** 이슈 하나를 구현 세션이 브랜치에서 만들고, 읽기만 하는 독립 검증 세션이 완료 기준별로 판정한 뒤 병합한다([workflow.md](Docs/Guides/workflow.md)).
