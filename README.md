# Unity 버추얼 라이브 파이프라인 실험실

녹화된 댄스 모션캡처를 실시간 스트림처럼 받아, 체형이 다른 VRM 아바타 두 명에게 같은 프레임으로 입히고, Syphon으로 OBS에 송출하는 Unity 6.7 제작 툴이다. 모션캡처 장비 없이 녹화 데이터와 맥북 한 대로 만들었다.

무대 카메라 화면. 결함 없는 녹화를 받아 두 아바타가 같은 프레임에 춘다(20초, 앞 10초는 `Wide`, 뒤 10초는 `TwoShot` 구도). 왼쪽은 VRoid AvatarSample_C, 오른쪽은 AvatarSample_A다.

https://github.com/user-attachments/assets/0af09e99-ac5c-4202-8e00-f5ba09e2dbcd

입력이 나빠져도 보정이 화면을 지킨다. 같은 녹화에 송신기가 끊김, 왼팔 가림, 떨림을 넣고, 왼쪽은 클린업(메우기, 떨림 필터)과 발 고정을 모두 끈 무대, 오른쪽은 모두 켠 무대다. 같은 시각의 프레임이다. 끄면 입력이 돌아오는 순간 자세가 한 프레임에 건너뛰고 관절이 떨리며, 켜면 0.3초에 걸쳐 섞여 넘어가고 떨림이 줄어든다.

https://github.com/user-attachments/assets/5476cd90-6efa-4cc5-be0d-e3555fb9a484

*두 영상은 녹화 입력을 한 프레임씩 그린 것이다. 실시간 송출 화면인 M2 시연(OBS 창과 Unity 에디터 창)과 M3 전후 영상은 [Evidence 연대표](Docs/Evidence/README.md)에 있다.*

## 되는 것

- Python 송신기가 BVH 클립을 원래 속도로 UDP에 흘려보낸다. Unity는 그것을 실시간 입력처럼 받는다.
- 입력 어댑터가 BVH 뼈 이름과 좌표계를 표준 모션 프레임(Humanoid 뼈 회전, 엉덩이 위치, 송신·수신 시각, 신뢰도)으로 바꾼다. 그 뒤 단계는 입력이 무엇인지 모른다.
- Humanoid 근육 공간을 거쳐 키가 다른 두 아바타에 같은 프레임을 입힌다.
- 무대(바닥, 툰 캐릭터 기준 조명: 디렉셔널 주광 하나와 약한 필·림, 포스트 프로세싱, 카메라 구도 3개)는 런타임에 코드로 만든다. 조명은 렌더링 레이어로 나눠, 캐릭터 조명은 아바타만, 세트 조명은 바닥, 단, 배경 벽, 빛 막대만 비춘다.
- 아바타를 불러올 때 VRM의 툰 재질을 Unity Toon Shader로 바꾸고 그림자 경계, 림, 외곽선 값을 무대에 맞춘다. 아바타 파일은 바꾸지 않는다.
- 무대 카메라를 Syphon으로 OBS에 보내고, Unity 화면 구석에 입력 수신부터 렌더 끝까지의 지연(최근 2초 평균·최대)을 보인다.
- 송신기가 시드를 고정해 결함을 넣는다: 끊김, 관절 묶음 가림, 관절 회전 떨림. 같은 시드면 같은 시퀀스에 같은 결함이 들어간다.
- 클린업이 끊기거나 가려진 동안 마지막 자세로 메우고 입력이 돌아오면 0.3초에 걸쳐 섞는다. 떨림은 관절마다 One Euro filter로 줄인다.
- 발 고정이 땅에 닿은 발을 디딘 자리의 바닥에 둔다. 아바타마다 UniVRM이 실제 뼈를 확정한 뒤 다리 IK로 고친다.
- Unity 창 왼쪽 위의 운영자 콘솔에서 Play 중에 카메라 구도를 바꾸고(키 1·2·3), 메우기·떨림 필터·발 고정을 켜고 끄고, 실행 중인 송신기의 결함을 켜고 끄며(UDP 39601), 입력 소스 상태와 지연을 본다. 클린업과 보정의 스위치는 0.3초에 걸쳐 섞여 무대가 튀지 않는다.
- 입력이 끊기거나 깨진 패킷과 NaN이 들어와도 예외 없이 마지막 자세를 유지한다.

## 직접 돌려 보기

```bash
python3 Tools/run_demo.py
```

BVH 송신기를 백그라운드로 켜고, 이 프로젝트를 연 Unity 에디터(없으면 새로 연다)에서 데모 장면을 열어 Play 모드로 들어간다. Ctrl+C로 끝내면 송신기와 Play 모드도 함께 멈춘다. `--input mvn`을 붙이면 같은 클립을 MVN 실시간 스트림 형식(UDP 9763)으로, `--input vmc`를 붙이면 VMC 프로토콜(OSC over UDP 39539)로 보내고 무대도 그 형식을 받는다. 어느 쪽이든 운영자 콘솔의 결함 칸이 송신기의 끊김·가림·떨림을 켜고 끈다. `--input webcam`을 붙이면 송신기 대신 웹캠 추적기(UDP 39700)를 전용 가상 환경의 Python으로 띄워 두 아바타가 사람의 상체와 얼굴을 따라 한다(`--camera`로 카메라 번호). 실제 입력이라 결함 옵션이 없고 콘솔의 결함 칸은 "이 입력에는 결함 제어가 없다"를 보인다. 처음 한 번은 가상 환경과 모델을 준비한다(`python3 -m venv Tools/webcam/.venv`, `Tools/webcam/.venv/bin/pip install -r Tools/webcam/requirements.txt`, `python3 Tools/fetch_webcam_models.py`). 카메라가 없거나 권한이 없어 추적기가 멈추면 그 이유를 한 줄로 찍고 끝난다. 아바타 파일이나 BVH 클립, 웹캠 가상 환경이나 모델이 없으면 준비 명령을 알려 주고 멈춘다. Photon SDK는 데모에 필요 없다. 옵션은 `--help`에 있다.

`--role-session`을 붙이면 에디터를 모션 오퍼레이터로, 맥용 빌드를 카메라 디렉터로 같은 Photon Fusion 세션에 띄운다(세션 이름은 `--session`, 없으면 실행마다 새로). 디렉터가 컷하면 오퍼레이터의 송출 화면이 따라 바뀐다. Photon SDK와 App ID(아래 "환경"), 빌드가 필요하고, 빌드가 없으면 빌드 명령을 알려 주고 멈춘다. `--receive-impairment wifi`처럼 프리셋(`none`, `lan`, `wifi`, `bad`)을 주면 디렉터가 받은 포즈에 지연·흔들림·잃음을 흉내 낸다. Photon 클라우드로 가는 실제 UDP에 거는 것은 `sudo python3 Tools/net_impair.py on wifi`(거둘 때 `off`)다.

## 개발 로그

| 마일스톤 | 한 줄 | 글 |
| --- | --- | --- |
| M1 | 녹화 안무를 실시간처럼 받아 두 아바타가 같은 프레임에 추고 OBS로 나가기까지 | [M1 개발 로그](Docs/DevLog/M1.md) |
| M2 | 송신기가 넣은 끊김·가림·떨림을 클린업과 발 고정으로 버티고, 운영자 콘솔에서 켜고 끄기까지 | [M2 개발 로그](Docs/DevLog/M2.md) |
| M3 | 툰 주광, Unity Toon Shader, 캐릭터·세트 조명 나누기로 얼굴과 흰 옷이 제 색으로 보이기까지 | [M3 개발 로그](Docs/DevLog/M3.md) |

## 구조

```mermaid
flowchart LR
    subgraph Sources["입력 (별도 프로세스)"]
        Rec["BVH 송신기<br/>녹화 모캡 · 결함 주입"]
        Xs["Xsens MVN 형식 송신기"]
        Cam["웹캠 추적기"]
    end
    subgraph Unity["Unity 제작 툴"]
        Ad["입력 어댑터"] --> Std["표준 모션 프레임"]
        Std --> Clean["클린업<br/>메우기 · 떨림 필터"]
        Clean --> Ret["Humanoid 리타기팅"]
        Ret --> IK["IK 보정<br/>발 고정"]
        IK --> Stage["무대<br/>VRM 아바타 2명 · 카메라"]
        Stage --> Out["Syphon 송출<br/>지연 표시"]
        Console["운영자 콘솔"] --- Stage
        Net["Photon 역할 세션"] -.- Stage
    end
    Rec -- "UDP 39600" --> Ad
    Console -- "UDP 39601<br/>결함 제어" --> Rec
    Xs -.-> Ad
    Cam -.-> Ad
    Out --> OBS["OBS"]

    classDef planned fill:#f2f2f2,stroke:#9e9e9e,stroke-dasharray:4 3,color:#8a8a8a
    class Xs,Cam,Net planned
```

실선은 만든 것, 회색 점선은 만들지 않은 것이다.

- **입력:** 송신기는 별도 프로세스다. UDP 패킷 형식과 표준 모션 프레임의 경계는 [ADR-0001](Docs/Decisions/0001-motion-input-wire-format.md)에 있다. BVH 뼈 이름과 좌표계는 입력 어댑터 안에만 있어, 다른 입력은 어댑터 하나로 붙는다.
- **처리 순서:** 클린업과 리타기팅은 `Update`에서 컨트롤 리그를 움직이고, UniVRM이 `LateUpdate`에서 실제 뼈를 확정한 뒤 발 고정이 그 뼈를 고치고 무대 카메라와 송출이 따른다. 실행 순서는 `DefaultExecutionOrder`로 고정했다.
- **어셈블리:** 한 방향으로만 참조한다. `Input`은 아무것도 참조하지 않고, `Cleanup`은 `Input`, `Retarget`은 `Input`과 `Cleanup`, `Stage`는 `Input`, `Retarget`, `Cleanup`을 참조한다. `Output`은 `Input`, `Retarget`, `Stage`를, `Console`은 `Input`, `Stage`, `Output`을 참조한다. 클린업은 아바타를, 리타기팅은 UniVRM을, 무대는 송출과 콘솔을 모른다.

## 잰 것

### 리타기팅 방향 오차

- **결과:** 평균 2.2°, 최대 11.4°. M1 무대(VRM1_Constraint_Twist_Sample, Seed-san 0.85배)에서는 평균 2.3°, 최대 14.2°였다.
- **조건:** 짧은 춤 클립(`dataset-1_dance-short_normal_001.bvh`) 64프레임(1초마다). 무대의 두 아바타(VRoid AvatarSample_A, AvatarSample_C)에서 주요 뼈 9개(엉덩이→목, 위·아래팔, 허벅지, 정강이)의 방향을 BVH 원본 관절 위치로 계산한 방향과 비교했다. 표본 1152개. 최대는 AvatarSample_A의 엉덩이→목이다.
- **재현:** PlayMode 테스트 `RetargetTests.Retarget_RecordedClip_BothStageAvatarsFollowSourceBoneDirections`

### 클린업 전후, 섞인 결함

- **결과:** 끊김·가림에서 돌아온 뒤 0.5초 안의 최대 튐이 133.6°/프레임에서 29.7°로 줄었다(같은 틱 원본 39.6°). 떨림 RMS는 8308에서 3460 °/s²로 줄었다(원본 3239). 대신 기본 필터의 지연으로 원본과의 자세 오차 평균이 3.71°에서 8.01°로 늘었다.
- **조건:** 짧은 춤 클립 송신기 출력 26.7초(시퀀스 2450\~3249)에 시드 24의 끊김(1초)·왼팔 가림(1.5초)·떨림(RMS 3°, 2초)을 넣었다. 클린업 끔과 메우기+One Euro filter 기본값(1 Hz, β 0.01)을 프레임 단위로 재생해 비교했다. 무대 두 아바타의 주요 뼈 9개를 쟀고 발 고정은 껐다.
- **재현:** `python3 Tools/compare_cleanup.py`, 실행 라벨 `78-cleanup-compare-1`. 다른 설정과 결함별 줄은 [비교 표](Docs/Evidence/2026-12-16-cleanup-compare/results.md)에 있다.

### 클린업 지연

- **결과:** 받은 프레임이 아바타에 입혀지기까지(t1→t2) 섞인 결함에서 클린업을 끄면 평균 8.31 ms(p95 15.92 ms), 메우기+필터 기본값이면 평균 8.07 ms(p95 15.96 ms)였다. 결함 5종과 설정 3가지의 15조합 모두 평균 8.07\~9.23 ms, p95 15.88\~16.37 ms라 클린업이 더하는 시간은 보이지 않았다. 값의 대부분은 다음 Unity 프레임(60 fps, 16.7 ms)을 기다리는 시간이다.
- **조건:** 위 클린업 비교와 같은 클립, 구간, 시드 24의 결함을 실시간 송신기로 보내 main 체크아웃에서 쟀다. 렌더가 없는 batch 모드 PlayMode 테스트에서 `Application.targetFrameRate`를 60으로 두었고, 기기는 Apple M1 Pro(macOS 27.2.1)다. 끊긴 동안 클린업이 메운 프레임은 표본에서 뺐다.
- **재현:** `python3 Tools/measure_cleanup_latency.py`, 실행 라벨 `m2-cleanup-latency-1`. 결함별 줄은 [지연 표](Docs/Evidence/2026-12-16-cleanup-compare/latency.md)에 있다.

## 범위

포즈 인식 모델 학습, 무대 모델링과 유료 에셋, 웹캠 전신 추적, 기능만 많은 UI는 만들지 않는다. 무대는 기본 도형으로 두고, 시각 품질은 조명, 포스트 프로세싱, 카메라 구도에 정해진 시간만 쓴다. 캐릭터 화면 품질만 그 예외로 따로 시간을 들인다([ADR-0003](Docs/Decisions/0003-character-quality-milestone.md), [ADR-0002](Docs/Decisions/0002-visual-quality-budget.md)를 대체).

## 출처와 라이선스

이 저장소의 코드는 [MIT](LICENSE)다. 아래 데이터와 에셋은 예외이며 각자의 라이선스를 따른다. 전체 목록과 저장소에 넣는지 여부는 [Docs/Assets.md](Docs/Assets.md)에 있다.

- **모션 데이터:** [Bandai-Namco-Research-Motiondataset](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) © 2022 Bandai Namco Research Inc., [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). 춤 클립 두 개를 [MotionData/](MotionData/BandaiNamco/README.md)에 그대로 넣었다. 그 클립에서 만든 테스트 고정값(`Assets/Tests/EditMode/Fixtures/`의 `joint_stream_v1_*.bytes`, `Assets/Tests/PlayMode/Fixtures/`의 `retarget_short_clip*`)도 같은 CC BY-NC 4.0이다. 비상업 포트폴리오에만 쓴다.
- **아바타:** 무대의 VRoid AvatarSample_A, AvatarSample_C — VRoid Project, [VRoid 샘플 모델 이용 조건](https://vroid.pixiv.help/hc/ja/articles/4402394424089). M1 기록과 시연 영상의 Seed-san © VirtualCast, Inc. — [VRM Public License 1.0](https://vrm.dev/licenses/1.0/), VRM 사양 저장소 샘플. VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc. — VRM Public License 1.0, VRM 사양 저장소 샘플. 모두 저장소에 넣지 않는다. 받는 법과 SHA-256은 `Tools/fetch_avatars.py`에 있다(VRoid 샘플은 로그인이 필요해 사람이 받는다).
- **글꼴:** Noto Sans KR, [SIL Open Font License 1.1](Assets/VirtualLive/UI/Resources/VirtualLiveUI/Fonts/OFL.txt).

## 환경

- macOS, Apple Silicon
- Unity 6.7 LTS
- Python(송신기와 웹캠 추적기)
- OBS Studio
- Photon Fusion 2 SDK와 App ID는 저장소에 없다. 데모와 대부분의 테스트는 SDK 없이 돈다. 네트워크 작업과 Fusion 테스트에는 아래를 한 번 한다.
  1. Photon에 로그인한 브라우저로 [SDK 다운로드](https://doc.photonengine.com/fusion/current/getting-started/sdk-download)에서 Fusion 2.1.4 `.unitypackage`를 받는다.
  2. 에디터를 닫고 `Tools/import_photon_fusion.sh <받은 .unitypackage>`로 넣는다.
  3. [Photon 대시보드](https://dashboard.photonengine.com/)에서 Fusion 앱을 만들고, 에디터 메뉴 `Tools/Fusion/Realtime Settings`의 `App Id Fusion` 칸에 App ID를 넣는다. 값은 `Assets/Photon/Fusion/Resources/PhotonAppSettings.asset`에 저장되고, 이 파일은 `.gitignore`에 있어 커밋되지 않는다.
- 맥용 빌드(`Builds/macOS/VirtualLive.app`)에는 그 체크아웃의 App ID가 들어간다. 빌드를 저장소에 넣거나 외부(공유 드라이브, 채팅, 릴리스 등)에 올리지 않는다. `Builds/`는 `.gitignore`에 있다.

## 더 읽을 거리

- **구조:** 계층, 데이터 흐름, 지켜야 할 불변식은 [ARCHITECTURE.md](Docs/ARCHITECTURE.md)에 있다.
- **결정 기록:** 입력 형식, 시각 품질 예산 같은 결정과 버린 대안은 [ADR](Docs/Decisions/README.md)에 있다.
- **기록:** 처음 된 순간과 전후 비교 이미지, 시연 영상은 [Evidence 연대표](Docs/Evidence/README.md)에 있다.
- **작업 방식:** 이슈 하나를 구현 세션이 브랜치에서 만들고, 읽기만 하는 독립 검증 세션이 완료 기준별로 판정한 뒤 병합한다([workflow.md](Docs/Guides/workflow.md)).
