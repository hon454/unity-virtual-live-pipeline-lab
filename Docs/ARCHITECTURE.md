# 구조

지금 이 프로젝트가 어떻게 생겼는지를 적는다. 왜 그렇게 정했는지는 [Decisions](Decisions/README.md)에 있다. 구조를 바꾸는 PR은 이 문서도 함께 고친다. 아직 만들지 않은 부분은 "(계획)"으로 표시한다.

## 한눈에 보기

```mermaid
flowchart LR
    subgraph Sources["입력 (별도 프로세스)"]
        Rec["녹화 모캡 송신기<br/>BVH · 결함 주입"]
        VmcSend["VMC 형식 송신기<br/>녹화 클립"]
        Xs["MVN 형식 송신기<br/>녹화 클립"]
        Cam["웹캠 추적기<br/>얼굴 · 상체"]
    end
    subgraph Unity["Unity 제작 툴"]
        Ad["입력 어댑터<br/>IMotionSource"] --> Std["표준 모션 프레임"]
        Std --> Clean["클린업<br/>Update 100"]
        Clean --> Ret["리타기팅<br/>Update 100"]
        Ret --> Face["표정<br/>Update 200"]
        Face --> Vrm["UniVRM 실제 뼈 · 표정<br/>LateUpdate 11000"]
        Vrm --> IK["아바타별 보정(IK)<br/>LateUpdate 11500"]
        IK --> Stage["무대 카메라<br/>LateUpdate 11500, 보정 다음"]
        Stage --> Out["송출 · 지연 표시<br/>LateUpdate 12000 · 렌더 끝"]
        Ret -. "LastFrame" .-> VmcOut["VMC 출력(기본 꺼짐)<br/>LateUpdate 12100"]
        Console["운영자 콘솔<br/>Update · 화면 왼쪽 위"] --- Stage
        Ret -. "LastFrame" .-> Net["역할 세션<br/>Photon Fusion · LateUpdate"]
        Net -. "원격 입력(디렉터)" .-> Ad
    end
    Rec -- "UDP 39600" --> Ad
    Console -- "UDP 39601<br/>결함 제어" --> Rec
    VmcSend -- "UDP 39539<br/>VMC" --> Ad
    Xs -- "UDP 9763" --> Ad
    Cam -- "UDP 39700" --> Ad
    Out -- Syphon --> OBS["OBS"]
    VmcOut -- "UDP 39539<br/>VMC" --> VmcTool["VMC 받는 도구"]
    Net <-- "비신뢰 RPC 포즈 패킷<br/>신뢰 RPC 컷 명령" --> Cloud["Photon 클라우드<br/>Shared 모드"]
    Net -. "디렉터 컷 · 컷 잠금(오퍼레이터)" .-> Stage
```

## 코드 지도

| 위치 | 하는 일 | 상태 |
| --- | --- | --- |
| `Assets/VirtualLive/` | 이 프로젝트의 코드. 영역마다 어셈블리(asmdef) 하나 | `Input/`, `Cleanup/`, `Retarget/`, `Stage/`, `Output/`, `Console/`, `Network/`, `Network.Fusion/`(SDK가 있을 때만 컴파일), `Editor/` 있음 |
| `Assets/VirtualLive/Input/MotionMath.cs`, `Input/Vmc/VmcNames.cs`, `MotionFrame.StandingHipsHeight` | 영역이 같이 쓰는 도우미와 상수(#242). 유한 검사, 쿼터니언 정규화(길이 제곱 1e-8 미만은 "거의 0")·켤레, 선 엉덩이 높이 0.92 m, VMC 주소와 뼈 이름 표와 기본 포트 39539(VMC 어댑터와 VMC 출력이 같이 쓴다, #281). 모든 영역이 참조하는 `VirtualLive.Input`에 두어 어댑터가 서로를 참조하지 않는다. 영역마다 사본을 다시 쓰지 않는다 | 있음 |
| `Assets/VirtualLive/Cleanup/` | 입력과 리타기팅 사이의 클린업(아래 "클린업"). `MotionCleanup`이 가림·끊김·소스 전환·엉덩이 점프·떨림 필터·켜고 끄기 섞기를 맡고 공개 API를 모두 쥔다. 그 위에 얹는 대기 자세 층과 대기 자세 회전은 `StandbyLayer`(#246), 모든 섞기가 쓰는 smoothstep은 `BlendCurve`, 필터 매개변수는 `OneEuroSettings`다. `StandbyLayer`와 `BlendCurve`는 어셈블리 밖에서 보이지 않는다 | 있음 |
| `Assets/VirtualLive/UI/` | 운영자 화면(지연 표시, M2 운영자 콘솔)이 같이 쓰는 UI Toolkit 테마, USS, 폰트. 코드는 없다 | 있음 |
| `Assets/Scenes/Stage.unity` | `StageBootstrap`, `StageOutput`, `OperatorConsole`, `MotionInputSelector`가 붙은 GameObject 하나만 있는 장면. 에디터 스크립트가 만든다 | 있음 |
| `Assets/Tests/EditMode/` | 순수 로직 테스트 | 있음 |
| `Assets/Tests/PlayMode/` | 패키지 스모크 테스트, 런타임 테스트. Photon SDK 없이 컴파일된다 | 있음 |
| `Assets/Tests/Shared/` | EditMode, PlayMode, PlayMode.Fusion 테스트가 함께 쓰는 테스트 자료(`Tests.Shared`, 테스트는 없다, `VirtualLive.Input`만 참조). 웹캠 팔 자세 표 `WebcamArmPoses`, 다리를 추적하지 않는 VMC 도구의 데이터그램 `VmcToolDatagram`, 한 프레임 회전 변화 상한 `MotionTestLimits.StepLimit`, GC.Alloc 표본 세기와 Fusion RPC 상한 `GcAllocCounter` | 있음 |
| `Assets/Tests/PlayMode.Fusion/` | Photon Fusion 스모크 테스트, 포즈 패킷 RPC 한도 테스트, 역할 세션 테스트(러너 둘), 디렉터 컷 테스트(무대 둘, 러너 둘). SDK가 있을 때만 컴파일된다(`FusionTestsGate`) | 있음 |
| `Assets/Avatars/` | 아바타. `Downloaded/`는 받는 샘플(커밋 안 함) | 있음 |
| `Assets/Photon/` | Photon Fusion SDK(커밋 안 함, 설정 파일만 커밋) | 있음 |
| `MotionData/` | 커밋하는 모캡 클립과 출처 | 있음 |
| `Tools/` | Python 송신기와 추적기, 받는 스크립트, SDK 가져오기. 테스트는 `Tools/tests/` | BVH 송신기와 결함 단계(`sender_faults.py`), 같은 클립을 MVN 형식과 VMC 형식으로 보내는 송신기(`mvn_udp_sender.py`, `vmc_udp_sender.py`, T자세 표는 `humanoid_pose.py` 한곳), 결함 켜기·끄기 제어 입력(`sender_control.py`), 데모 실행기(`run_demo.py`. 앞 데모의 송신기가 결함 제어 포트를 놓기까지 5초 기다리고, 그래도 차 있으면 쥔 프로세스를 알리고 아무것도 띄우지 않는다 #253, `--webcam-video`로 카메라 대신 영상 파일을 추적기에 넣는다), 시연 대본 진행(`demo_script.py`, 대본 `demo_scripts/`), 시연 편집기(`demo_edit/`, 테이크에 칸 외곽선·자막·진행 막대·웹캠 랜드마크 칸을 겹친다. ffmpeg를 부르고 웹캠 가상 환경으로 돈다), 수신 확인 스크립트, 받는 스크립트, 외부 VMC 도구 기록기(`vmc_tool_log.py`), 테스트용 녹화 묶음 스크립트, 결함 비교 녹화와 비교 표 실행기(`make_fault_recordings.py`, `compare_cleanup.py`), 클린업 지연 측정기(`measure_cleanup_latency.py`), 클립 경계 녹화(`make_boundary_recording.py`), 역할 세션의 망 흔들림 걸기와 원격 수치 표(`net_impair.py`, `net_check_table.py`), 웹캠 추적기(`webcam_tracker.py`, 코덱 `webcam_stream.py`, 모델 받기 `fetch_webcam_models.py`, 전용 가상 환경 `webcam/`) 있음 |
| `Docs/` | 문서. 지도는 [AGENTS.md](../AGENTS.md) | 있음 |

어셈블리는 `VirtualLive.<영역>`으로 이름 짓고 영역은 [writing.md](Guides/writing.md) "scope"를 따른다. 표준 데이터 형식을 담는 `VirtualLive.Input` 어셈블리는 다른 영역 어셈블리를 참조하지 않는다. `VirtualLive.Cleanup`은 `VirtualLive.Input`만 참조한다. `VirtualLive.Retarget`은 `VirtualLive.Input`과 `VirtualLive.Cleanup`만 참조하고 UniVRM을 모른다. `VirtualLive.Stage`가 셋을 참조해 무대에서 잇는다. `VirtualLive.Output`은 `Input`, `Retarget`, `Stage`와 KlakSyphon을 참조하고, 무대 코드는 송출을 모른다. `VirtualLive.Console`은 `Input`, `Stage`, `Output`과 Input System을 참조하고, 무대와 송출 코드는 콘솔을 모른다. `VirtualLive.Network`는 `VirtualLive.Input`만 참조하고 Fusion을 참조하지 않는다(`overrideReferences`로 미리 컴파일된 DLL도 받지 않는다). 그래서 SDK 없는 체크아웃에서도 컴파일된다. Fusion을 쓰는 런타임 코드는 `VirtualLive.Network.Fusion`(`Assets/VirtualLive/Network.Fusion/`) 하나에만 있고, 아래 "역할 세션"의 게이트로 SDK가 있을 때만 컴파일된다. 이 어셈블리가 `Network`, `Input`, `Retarget`, `Stage`, `Console`, `Output`을 참조하고 반대 방향 참조는 없다.

## 무대

`VirtualLive.Stage` 어셈블리가 무대를 런타임에 코드로 만든다. 장면 파일에는 GameObject 하나에 `StageBootstrap`, 송출 컴포넌트 `StageOutput`(아래 "송출"), `OperatorConsole`과 `MotionInputSelector`(아래 "운영자 콘솔")만 있다.

- `StageLayout`: 아바타 파일과 배치, 조명, 카메라 구도의 고정 값. 무대의 배치와 조명 값은 여기에 있다. 아바타 재질에 걸리는 림 몫과 환경광은 `ToonMaterialConverter`(`StageRimShare`, `AmbientIntensity`)에, 블룸 세기·산란과 비네트는 `StageBuilder`의 Volume에 있다(블룸 임계 `BloomThreshold`는 `StageLayout`). 아바타는 VRoid AvatarSample_C(1.767 m, 화면 왼쪽 x = 0.85)와 AvatarSample_A(1.558 m, 오른쪽 x = −0.85)이고 스케일을 걸지 않는다(#7). 두 파일은 VRM 0.x라 불러올 때 1.0으로 바뀐다.
- `StageBootstrap`: `Start`에서 `Build()`를 돈다. 다시 부르면 이전 무대를 지우고 같은 값으로 다시 만든다. 아바타 파일이 없으면 받는 명령(`python3 Tools/fetch_avatars.py`)을 경고로 찍고 `MissingAvatars`로 멈춘다. 불러오기에 실패해도 예외를 던지지 않고 `Failed`가 된다. 아바타를 세운 뒤 같은 GameObject의 `HumanoidRetargeter`에 두 아바타를 목표로 넣고(아래 "리타기팅"), 같은 GameObject의 `StageFaceExpressions`(`Face`)에도 넣는다(아래 "표정"). 클린업은 `CleanMotion`(인스펙터의 `cleanMotion`, 기본 켜짐)으로, 그 안의 떨림 필터는 `SmoothMotion`(`smoothMotion`, 기본 켜짐)으로 끄고 켜며, 필터 파라미터는 `Smoothing`(`smoothing`)이다. 발 고정은 `LockFeet`(`lockFeet`, 기본 켜짐)로 끄고 켜며 섞기·엉덩이 내림 값은 `FootLockSettings`(`footLock`)다. 디딤은 리타기터의 원본 판정(`Retargeter.FootContact`, 아래 "발 고정")을 두 아바타가 같이 쓰고, 아바타를 리타기터에 넣을 때 캐릭터별 보정을 함께 넣는다(아래 "체형"). Play 중에 바꿔도 바로 적용되고 셋 다 섞어 넘어간다. 운영자 콘솔의 클린업·보정 칸이 이 셋을 켜고 끈다. `MotionSource`를 `Build` 전에 넣으면 그 입력을 쓰고 닫지 않는다. 넣지 않으면 기본 입력을 `OpenDefaultMotion`(포트를 받아 `IMotionSource`를 여는 함수)으로 `MotionPort`에 직접 열고 파괴될 때 닫는다. 무대는 입력 어댑터 타입을 모른다(불변식 1). 여는 함수와 포트는 무대 밖에서 넣고, 장면에서는 콘솔 어셈블리의 입력 고르기(아래 "운영자 콘솔"의 `MotionInputSelector`)가 자기 목록의 `bvh` 항목(UDP 39600)을 넣는다. 여는 함수가 없으면 기본 입력도 없다. 그 포트를 열지 못해 기본 입력이 `Stopped`로 남으면 `ReopenMotion()`이 닫고 같은 함수로 다시 연다(아바타는 그동안 마지막 자세). 다시 열 수 있는 것은 무대가 직접 연 기본 입력뿐이고(`CanReopenMotion`), 밖에서 넣은 입력은 넣은 쪽이 연다. 다른 입력은 무대 밖에서 `MotionSource`로 넣고, 장면에서는 역시 입력 고르기가 넣는다.
- `StageBuilder`: 바닥, 원형 단, 배경 벽, 빛 막대(기본 도형), 조명, 전역 Volume(톤매핑 끔, 블룸, 비네트), 출력 카메라와 구도별 `CinemachineCamera`를 만든다. 조명은 URP 렌더링 레이어로 둘로 나뉜다(#133). 캐릭터 조명(디렉셔널 주광 `KeyLight` 하나가 명암과 그림자를 정하고, 약한 필 스포트와 뒤의 림 스포트 둘이 돕는다. #126)은 `Character` 레이어(렌더링 레이어 1)의 아바타 렌더러만 비춘다. 세트 조명(`StageLayout.SetLights`: 단 위에 빛 웅덩이를 만드는 `FloorPool`, 배경 벽의 `BackdropWash`)은 `Set` 레이어(렌더링 레이어 2)의 바닥, 단, 배경 벽, 빛 막대만 비춘다. 세트 재질(URP Lit)은 `Resources/ShaderKeep/StageLit` 틀을 복제해 만들고(플레이어에서는 기본 도형에 URP 재질이 붙지 않는다, #30) 환경 반사를 꺼서, 세트의 밝기는 세트 조명만 정한다. 그래서 세트는 주광이나 반사로 고르게 밝혀지지 않고 단 가운데만 밝다. 바닥의 아바타 그림자는 `FloorPool`이 드리운다(그림자 레이어만 `Character`). `FloorPool`은 주광과 같은 방위에서 더 가파르게(바닥에서 약 65°) 비춰 머리 그림자까지 단 위에 떨어진다(#137). 환경광(Flat)은 레이어를 따르지 않아 둘 다에 닿는다. Unity Toon Shader 0.16.1은 URP의 `_LIGHT_LAYERS`로 주광과 추가 조명 모두 레이어를 맞춰 본다. 후처리는 캐릭터와 배경으로 나누지 않고 전역 Volume 하나를 카메라 하나가 받는다. 나누려면 카메라를 둘로 쌓아 그리기를 두 번 해야 하고 외곽선·그림자·송출 캡처 경로를 다시 확인해야 하는데, 톤매핑이 꺼져 있어 둘이 다르게 받을 효과가 없다(#135). 블룸 임계(선형 1.781)는 아바타의 가장 밝은 화소보다 높게 잡았지만, URP 블룸은 임계의 절반(약 0.89)부터 조금씩 걸린다(1.4에서 약 5%, 1.78에서 약 12%. URP가 임계의 절반으로 고정한 무릎에서 셈한, 세기를 곱하기 전에 블룸으로 넘어가는 몫이라 세기를 0.8에서 1.0으로 올린 #254 뒤에도 같다). 그래서 블룸은 빛 막대에 가장 세게 걸리고 아바타의 밝은 곳에도 약하게 닿는다(#138). 아바타의 툰 재질 중 외곽선이 없는 것(반투명 제외)에만 기준선 외곽선을 건다. 런타임에 불러온 재질만 바꾸고 파일은 건드리지 않는다.
- `StageAvatarLoader`, `ToonMaterialConverter`(#131): 무대와 아바타 테스트가 아바타를 불러오는 한 길이다. `Vrm10.LoadPathAsync`에 `ToonMaterialDescriptorGenerator`를 넘기면, UniVRM이 MToon10 재질을 만든 직후 같은 재질 인스턴스를 Unity Toon Shader(`Toon/Toon`)로 바꾼다. 값은 `MToon10Context`로 읽어 근사로 옮긴다(기본색·그림자색·텍스처, `shadingToony`·`shadingShift` → Step·Feather, 외곽선 폭과 색, 림, 알파 모드와 렌더 큐). 둘째 그림자색은 첫째와 같게 두고 빛 상한(`_Is_Filter_LightColor`)은 켠다. 무대 기준값(#134): 환경광 `_GI_Intensity`는 1이다(UTS는 환경광을 텍스처 없이 envColor × 밝기로 더해, 어두운 무대 환경광에서는 대부분 스치는 각도의 환경 반사만 더해진다). 불투명·컷아웃 재질의 림은 무대 림 스포트 두 색(`StageLayout.RimKeySideColor`, `RimShadowSideColor`)의 0.6배를 주광 쪽과 반대쪽 림으로 그린다. UTS는 추가 조명을 명암 단계로만 더해 림 스포트가 윤곽을 세우지 못하기 때문이다. 반투명 재질(눈)은 MToon 림을 그대로 옮긴다. 재질 이름과 소유는 UniVRM 그대로이고 표정 런타임보다 먼저 바뀐다. 셰이더를 찾지 못하면 MToon10으로 남기고(외곽선 없음) 경고한다. 에디터에서는 늘 찾고, 빌드에서는 아래 `PlayerBuild`가 남기는 재질 덕에 찾는다. 그래서 MToon10으로 남는 길은 셰이더 패키지가 빠졌을 때의 안전망이다. UTS 외곽선은 셰이더 안의 패스(`SRPDefaultUnlit`)가 그리며 URP Depth Priming이 꺼져 있어야 보인다.
- `ToonBackFaces`(#31): UTS 0.16.1의 림 식 `abs(1 - N·V)`는 뒷면에서 법선을 뒤집지 않아 1을 넘고, 양면 재질의 뒷면(후드 안, 반바지 안쪽)이 통째로 림 색(연보라)이 된다. VRoid 아바타는 옷 전체가 양면 재질 하나라 림을 끄거나 뒷면을 버릴 수 없다. 그래서 `StageBuilder.ApplyAvatarLook`이 끝에 림을 켠 불투명·컷아웃 양면 재질을 둘로 나눈다: 원래 재질은 컬링 Back(앞면, 림과 외곽선 그대로), 그 서브메시를 거꾸로 감은 서브메시를 런타임 메시 끝에 더하고 림과 외곽선을 끈 재질 복사본(`… (BackFaces)`)을 붙인다. 화소마다 둘 중 하나만 그려지고 그림자는 둘 다 드리운다. 복사본은 아바타 GameObject의 `StageRuntimeAssets`가 정리한다. 아바타마다 서브메시 3개가 늘어 그리기 호출도 그만큼 늘지만 삼각형 수는 양면으로 한 번 그릴 때와 같다.
- `StageCameraDirector`: 구도(`Wide`, `TwoShot`, `LowAngle`) 사이의 컷 전환 API(`Cut`, `CutToNext`, `ShotChanged`). 브레인의 기본 블렌드가 Cut이다. 운영자 콘솔이 버튼과 키로 `Cut`을 부른다. `IsOnAir(shot)`은 브레인이 지금 그 구도의 카메라를 보이는지다(컷을 그 구도가 처음 그려진 렌더까지 재는 데 쓴다, 아래 "역할 세션"의 컷).
- 컷 잠금(`StageBootstrap.CutsLocked`, #187): 다른 누군가(원격 카메라 디렉터)가 컷을 쥐고 있다는 표시다. 켜져 있으면 운영자 콘솔의 카메라 칸이 버튼과 키를 끄고, 무대가 클립 경계에서 스스로 컷하지 않는다(#205, `StageLateUpdate.CutsLocked`로 넘긴다). 콘솔은 그대로 두고 경계 컷만 끄는 것은 `StageBootstrap.BoundaryCuts`다(디렉터 무대, 아래 "무대"의 `StageLateUpdate`). `Cut` 자체는 막지 않고, 표시를 켠 쪽(역할 세션)이 `Cut`을 부른다. 무대를 다시 만들어도 남도록 `StageCameraDirector`가 아니라 무대에 있다. 무대는 스스로 켜지 않고 장면에 저장하지 않는다.
- 원격 입력 표시(`StageBootstrap.MotionIsRemote`, #188): 무대가 다른 클라이언트의 포즈로 춤춘다는 표시다(원격 카메라 디렉터). 켜져 있으면 운영자 콘솔이 결함 칸을 숨기고 제어 소켓을 닫으며(묻지 않는다), 입력 칸의 "다시 열기" 버튼과 안내를 숨긴다. 결함을 걸 송신기도 다시 열 입력도 없기 때문이다. 같은 맥에서는 기본 제어 포트(39601)에 오퍼레이터의 송신기가 있어, 열어 두면 디렉터 콘솔이 오퍼레이터의 결함을 켜고 끌 수 있다. 컷 잠금처럼 넣은 쪽(역할 세션)이 켜고, 무대는 스스로 켜지 않고 장면에 저장하지 않는다.
- `StageLateUpdate`(`[DefaultExecutionOrder(11500)]`): 무대 루트에 붙는 `LateUpdate` 단계다. UniVRM이 실제 뼈를 쓴 뒤 아바타마다 보정(`IAvatarCorrection.Correct(StageAvatar)`)을 부르고 t3을 찍은 다음(`LastCorrectionTime`), 같은 메서드에서 `CinemachineBrain.ManualUpdate()`로 카메라를 갱신한다. 브레인은 `ManualUpdate` 방식이라 스스로 돌지 않는다. 스스로 돌면 브레인의 실행 순서(100)가 UniVRM(11000)보다 앞이라, 아바타를 따라가는 카메라가 보정 전의 뼈를 본다. 보정은 `StageBootstrap.AvatarCorrection`으로 넣고 무대를 다시 만들어도 남는다. 기본은 발 고정(`FootLockCorrection`, 아래 "리타기팅")이다. null을 넣으면 보정이 없고, 그래도 단계와 카메라 갱신은 매 프레임 돈다. 보정이 예외를 던지면 로그만 찍고 카메라는 그대로 갱신한다(불변식 5). 무대의 `HumanoidRetargeter`(`StageLateUpdate.Retargeter`, `Build`가 아바타를 불러오기 전에 넣는다)가 첫 프레임을 입히기 전(`HasPose`가 거짓)에는 보정을 부르지 않고 아바타 렌더러를 `forceRenderingOff`로 그리지 않는다(#204). 불러온 T자세가 송출되지 않고, 발 고정이 T자세 발 자리에 디뎠다가 원점에서 떨어진 첫 프레임에 다리를 그 자리로 늘여 아바타가 떠 보이지 않는다. 첫 프레임을 입힌 Unity 프레임부터 렌더러를 다시 그리고 보정을 부르며, 발 고정은 그때 아바타를 처음 만나 상태 없이 시작한다. 렌더러는 상태나 아바타 수가 바뀔 때만 찾아 바꾼다(프레임마다 할당 없음). `StageFirstFrameTests`가 첫 프레임 전 그려지는 아바타 렌더러 0개, 첫 프레임에 모두, 원점에서 1.6 m 떨어진 첫 프레임 뒤 1초 동안 보정이 바꾼 엉덩이 높이 1 cm 이하를 발 고정을 켜고 끈 두 경우에 본다(고치기 전 값은 [첫 프레임 기록](Evidence/2026-12-17-first-frame/results.md)).
  - **클립 경계(#205):** 리타기터가 새 프레임을 입힐 때마다(`AppliedFrameCount`) 그 엉덩이 위치(`LastFrame.HipsPosition`)를 직전에 입힌 프레임과 클린업과 같은 규칙(`MotionCleanup.IsHipsJump`, 시각은 `LastRetargetTime`)으로 견준다. 뛰었으면 그 Unity 프레임에 보정을 처음부터 시작하고(`IAvatarCorrection.ResetState`, 발 고정은 디딘 점과 속도를 잊는다) 보정 전에 `StageCameraDirector.Cut`으로 구도를 바꾼다. 브레인 갱신이 같은 메서드의 뒤라 점프한 프레임이 새 구도로 그려진다. 구도는 `StageLateUpdate.BoundaryShot`: 지금이 `LowAngle`이 아니면 `LowAngle`, `LowAngle`이면 `Wide`다(PR #209 결정 1). `Wide`와 `TwoShot`은 둘 다 정면에서 거리만 조금 달라(z 5.6 m·29°, 3.7 m·36°) 둘 사이의 컷은 점프를 가리지 못하고 화면이 튄 것처럼 보인다([경계 컷 기록](Evidence/2026-12-17-boundary-cut/shot-choice.png)). 무대 카메라는 고정이라 컷한 구도도 그 프레임에 바로 선다. 사람이 컷을 쥐고 있으면 보정만 처음부터 시작하고 컷하지 않는다(PR #209 결정 3: 사람이 컷을 잡고 있는 동안에는 아무도 고르지 않은 컷이 송출에 나가면 안 된다). 오퍼레이터 무대에서는 디렉터가 컷을 쥔 동안(`CutsLocked`, #187), 디렉터 무대에서는 역할 세션이 붙어 있는 동안 늘(`StageBootstrap.BoundaryCuts` 끔, `StageLateUpdate.BoundaryCuts`로 넘긴다)이다. `BoundaryCuts`는 `CutsLocked`와 달리 콘솔의 카메라 칸을 끄지 않는다. 그때는 경계의 순간이동이 컷 없이 한 프레임에 보이고, 디렉터가 손으로 컷해 가린다. 한 번 컷하면 1초(`BoundaryCutCooldownSeconds`, Unity unscaled 시간) 동안은 다시 뛰어도 보정만 다시 시작한다. 한 점프가 두 프레임에 나뉘어 들어오는 입력(원격 무대의 보간)이 두 번 컷하지 않게 한다. 경계와 컷은 `BoundaryCount`, `BoundaryCutCount`, `LastBoundaryUnityFrame`으로 센다. 프레임마다 할당과 예외가 없다(Cinemachine이 어떤 카메라로 처음 넘어갈 때 한 번 하는 할당 말고는). `StageBoundaryCutTests`가 2.5 m 뛰는 입력에서 같은 Unity 프레임의 경계·구도 바뀜·브레인이 그 구도를 보임, 그 뒤 1초 동안 엉덩이가 옆으로 움직인 거리 0.00 cm(미끄러짐 없음), 보정이 바꾼 엉덩이 높이 0.00 cm와 발이 엉덩이에서 0.09 m 안, 컷 잠금과 `BoundaryCuts` 끔에서 구도가 그대로임, 1초 안의 두 번째 점프는 컷하지 않음, 할당 없음을 본다. 보정을 처음부터 시작하지 않을 때의 값은 [경계 컷 기록](Evidence/2026-12-17-boundary-cut/results.md)에 있다.
- `VirtualLive.Editor`의 `StageEditorSetup`: `Stage.unity`를 만든다. 장면의 `StageOutput`에 패키지의 `SyphonResources`를 넣고 `OperatorConsole`과 `MotionInputSelector`(아래 "입력 고르기")를 붙인다. 여러 번 실행해도 결과가 같다.
- `VirtualLive.Editor`의 `PlayerBuild`(#30): 맥용 플레이어를 `Builds/macOS/VirtualLive.app`에 빌드한다(장면은 `Stage.unity` 하나). 무대는 셰이더를 이름으로 찾는데(UniVRM은 MToon10, 변환기는 `Toon/Toon`) 빌드는 빌드에 든 재질이 쓰는 셰이더와 `shader_feature` 키워드 조합만 넣는다. 그래서 알파 모드(불투명, 컷아웃, 반투명)마다 불러올 때 만들어지는 MToon10 재질과 그 재질을 바꾼 UTS 재질을 `Assets/VirtualLive/Stage/Resources/ShaderKeep/`에 둔다. 화면에 쓰이지 않고 변형을 남기는 일만 한다. 같은 폴더에 세트 재질의 틀(`StageLit`, 에디터의 URP 기본 재질을 복제한 것)과 빛 막대 변형(`StageLitLightBar`)도 둔다. MToon10 재질은 알파 모드와 외곽선 키워드만 남기므로, UTS가 빠져 MToon10으로 남는 경우 노멀 맵·발광 같은 다른 MToon10 변형은 빌드에 없을 수 있다. 빌드 전에 이 재질들의 키워드가 지금 불러올 때 만들어지는 것과 같은지 보고, 다르면 빌드하지 않는다(`PlayerBuildTests`도 같은 것을 본다). 빌드한 앱에는 아바타 파일이 들어 있지 않다. 앱은 `-avatarDirectory <폴더>` 인자로 아바타 폴더를 받고(`StageLayout.ResolveAvatarDirectory`), 없으면 에디터와 같은 `Application.dataPath` 아래 `Avatars/Downloaded`를 보다가 `MissingAvatars`로 멈춘다.

무대 코드는 아바타를 `Vrm10Instance`로만 들고 있다. 리타기팅이 이 아바타들의 컨트롤 리그를 움직인다.

## 클린업

`VirtualLive.Cleanup`의 `MotionCleanup` 하나가 입력과 리타기팅 사이에서 떨림을 거르고 가림과 끊김을 메운다. 표준 모션 프레임만 읽으므로 입력 어댑터는 클린업을 모르고, 새 어댑터를 붙일 때 고칠 것이 없다(불변식 1·2). `HumanoidRetargeter`가 하나를 들고(`Cleanup`) 자기 `Update`(실행 순서 100)에서 `IMotionSource.TryReadLatest` 대신 `Cleanup.TryRead(소스, MotionClock.Seconds, 프레임)`을 부른다. 그래서 클린업은 같은 `Update` 안에서 리타기팅 바로 앞에 돈다. 무대 밖에서 넣은 소스도 똑같이 거친다. `HumanoidRetargeter.Apply(frame)`로 직접 넣는 프레임은 거치지 않는다. 아래 "오래 끊기면"의 대기 자세는 그 위에 얹는 층이라 `StandbyLayer`에 따로 있다(#246). `MotionCleanup.TryRead`가 클린업(끈 동안에는 입력 그대로)으로 읽은 뒤 그 결과를 넘기고, `Standby`, `StandbyWeight`, `StandbyRotationOf`는 `MotionCleanup`이 그대로 내놓는다. 대기 자세 회전은 `StandbyLayer`가 한 벌 만들어 들고, 추적하지 않는 뼈(아래)도 그것을 읽는다. 숫자(`StandbyArmDownDegrees`, `StandbyBlendSeconds`, `StandbyHipsHeight`)는 공개 상수라 `MotionCleanup`에 남았다.

- **가림:** 믿지 않는 뼈, 곧 신뢰도가 문턱(아래 "신뢰도 문턱") 아래이거나 회전이 유한하지 않은(또는 크기가 거의 0인) 뼈는 클린업이 마지막으로 내보낸 회전과 신뢰도를 그대로 낸다. 한 번도 믿을 값이 없던 뼈(클립에 없는 손가락 등)는 identity와 신뢰도 0으로 둔다. 신뢰도가 돌아오면 붙잡고 있던 회전에서 새 회전으로 0.3초(`BlendSeconds`) 동안 smoothstep 가중치로 slerp해 넘어간다. 엉덩이 위치가 유한하지 않으면 이전 위치를 낸다.
- **신뢰도 문턱(#165, 이슈 #21 결정 4 "가"):** 신뢰도가 `ConfidenceThreshold`(기본 0.5) 아래로 떨어지면 그 뼈를 위의 가림과 똑같이 붙잡는다. 붙잡힌 뼈는 문턱에 `ConfidenceHysteresis`(기본 0.1)를 더한 값(0.6) 이상이어야 다시 믿고, 그때 0.3초 동안 섞어 돌아온다. 믿던 뼈는 문턱(0.5)까지 계속 믿는다. 그래서 신뢰도가 0.45와 0.55 사이를 오가면 붙잡힌 채로 있고 깜박이지 않는다. 두 경계를 매 프레임 넘나들어도 돌아올 때마다 섞기가 붙잡은 회전에서 새로 시작해(그 프레임의 가중치는 0) 한 프레임에 튀지 않는다. 뼈마다 직전 실제 프레임에서 믿었는지만 기억한다. 처음 보는 뼈와 소스가 바뀐 뒤의 뼈는 0.6이 필요하다. 신뢰도 0(과 NaN)은 문턱과 상관없이 믿지 않는다. 내보내는 신뢰도는 입력 값 그대로라(1을 넘으면 1), 믿은 0.55는 0.55로, 붙잡은 뼈는 마지막으로 믿은 값으로 나간다. 0이나 1만 내는 입력(BVH, MVN, VMC)은 1 ≥ 0.6, 0 < 0.5라 문턱 0·히스테리시스 0("0보다 크면 믿는다")일 때와 출력이 비트 단위로 같다(`MotionCleanupConfidenceTests`). 0\~1 사이 값은 지금 웹캠 입력만 낸다. 기본값은 `MotionCleanup.DefaultConfidenceThreshold`와 `DefaultConfidenceHysteresis` 한곳에 있다.
- **끊김:** 새 프레임 없이 0.1초(`GapSeconds`, 30 fps에서 3프레임)가 지나면 읽을 때마다 메운 프레임(`MotionFrame.IsFilled`)을 낸다. 마지막으로 내보낸 자세, 시퀀스, t0·t1을 그대로 되풀이한다. 한두 프레임 늦는 것은 흔들림이라 메우지 않는다. 메운 프레임 뒤 첫 실제 프레임이 오면 모든 뼈와 엉덩이 위치를 붙잡은 자세에서 0.3초 동안 섞어 새 자세로 넘어간다.
- **소스가 바뀌면(#181):** 클린업이 읽는 소스가 다른 `IMotionSource` 인스턴스가 되면 마지막으로 내보낸 자세를 붙잡는다. 새 소스의 첫 프레임이 오기 전까지는 위의 끊김과 같아서, 0.1초 뒤부터 메운 프레임으로 그 자세를 낸다. 첫 실제 프레임은 끊김에서 돌아올 때처럼 다룬다: 모든 뼈와 엉덩이 위치를 붙잡은 자세에서 섞고, 떨림 필터는 새 소스의 첫 회전에서 다시 시작한다. 섞는 시간만 다르다. 끊김 복귀의 0.3초(`BlendSeconds`)가 아니라 1초(`SourceSwitchBlendSeconds`, #226)다. 두 입력의 자세는 어떤 두 자세만큼이나 다를 수 있어서다(무릎 155°와 편 다리처럼). 1초 smoothstep의 가장 빠른 프레임은 차이 × 1.5 / 30이라 어떤 두 자세 사이도 한 프레임 20° 안이고, 90° 차이는 4.5°, 무릎 155° 차이는 7.75° 이하다(`MotionCleanupSourceSwitchTests`, `WebcamLegSwitchTests`). 대가로 바꾼 뒤 1초 동안은 상체를 포함한 모든 뼈와 엉덩이 위치가 새 입력을 늦게 따라간다. 새 입력과 남은 차이는 바꾸기 전 자세와의 차이의 0.1초 97%, 0.3초 78%, 0.5초 50%, 0.7초 22%이고 1초에 0이다. 바꾸는 1초 섞기가 끝나기 전에 새 소스가 끊겼다 돌아오면, 붙잡혔던 섞기 중간 자세에서 남은 차이를 다시 1초로 섞는다(`DropoutDuringTheSwitchBlend_KeepsSourceSwitchBlendSeconds`, `DeepKneel_DropoutDuringTheSwitchBlend_…`). 섞기가 끝난 뒤의 끊김 복귀와, 섞는 도중 가려졌다 돌아온 뼈는 0.3초다. 새 소스가 한 번도 믿을 값을 내지 않는 뼈(손가락 등)는 바꾸기 전 회전과 신뢰도를 계속 붙잡고, 나중에 처음 믿으면(화면에 들어온 팔) 가렸던 뼈가 돌아올 때처럼 0.3초 동안 섞는다. 뼈를 믿었는지는 소스마다 따로라, 바꾼 뒤의 뼈는 처음 보는 뼈처럼 0.6이 필요하다. 0.3초 섞기였을 때와 소스가 바뀌면 붙잡은 자세를 잊던 때의 수치는 [입력 전환 섞기 기록](Evidence/2026-12-17-console-input-switch/blend-length.md)에 있다.
- **엉덩이 점프(#205):** 실제 프레임의 엉덩이가 같은 소스의 지난 실제 프레임에서 옆으로(x, z) `HipsJumpMeters`(0.5 m) + `HipsJumpSpeed`(2 m/s) × 두 프레임 사이의 읽는 시각 차이보다 멀리 갔으면(`MotionCleanup.IsHipsJump`) 송신기의 클립 경계로 보고 엉덩이 위치를 섞지 않는다. 끊김에서 돌아오는 섞기가 시작될 참이든 도는 중이든 그 프레임에 새 자리를 그대로 내서, 경계 점프가 0.3초짜리 미끄러짐이 되지 않는다. 회전은 위대로 섞는다. 무대가 같은 규칙으로 컷한다. 기준은 PR #209 결정 2다. 0.5 m는 기본 두 클립에서 끊김으로 메우지 않는 0.1초 동안의 춤 이동보다 크고, 시간에 비례하는 몫(2 m/s)은 끊김 뒤 돌아오는 프레임이 그동안 춤이 옮겨 간 거리를 점프로 보지 않게 한다(근거가 된 클립 수치는 [경계 컷 기록](Evidence/2026-12-17-boundary-cut/results.md)). 경계는 0.18\~2.7 m라 0.18 m 경계만 점프가 아니다(한 프레임에 옮기고 컷하지 않는다). 2초 넘는 끊김 안에서 경계를 지나면 허용(4.5 m)이 커서 점프로 보지 않고 0.3초 동안 섞는다. 소스를 바꾼 첫 프레임은 점프로 보지 않고 위 "소스가 바뀌면"대로 섞는다. 떨림 필터는 엉덩이 위치를 거르지 않으므로 점프를 끌지 않는다. `MotionCleanupHipsJumpTests`가 이어진 프레임의 점프, 끊김 끝의 경계, 섞는 도중의 경계, 끊김 동안의 춤 이동(섞음), 할당 없음을 본다.
- **추적하지 않는 뼈(ADR-0005, 돌아오는 길이는 ADR-0006, #238):** 입력이 재지 않는다고 표시한 뼈(`UntrackedBones`)는 가림처럼 붙잡지 않고, 대기 자세의 그 뼈 회전(`StandbyRotationOf`)을 신뢰도 1로 낸다. 표시는 출력에도 그대로 남는다. 재던 뼈가 표시되면 보이던 회전에서 1초(`StandbyBlendSeconds`) 동안 섞어 내려가고, 다시 재면 붙잡힌 뼈처럼 문턱 + 히스테리시스(0.6)가 필요하며 그때 0.3초(`BlendSeconds`) × max(1, 보이던 회전과 잰 회전의 각 / 90°) 동안 섞어 돌아온다([ADR-0006](Decisions/0006-untracked-bone-return-length.md), #279). 90° 이하는 0.3초이고, 화면 밖 팔(75° 아래)이 든 팔(90° 위)로 돌아오는 165°는 0.55초다. 그래서 어느 각에서도 30 fps 한 프레임 15° 이하다(0.3초 고정이던 때 165°는 27.5°). 표시가 풀린 뒤 신뢰도가 몇 프레임 늦게 0.6에 닿아도(화면 가장자리로 들어오는 웹캠 팔) 그동안 쉬는 자세에 붙잡혀 있던 뼈라 같다. 길이는 돌아오는 첫 프레임에 뼈마다 한 번 정한다. 돌아오는 도중에 끊겼다 돌아오면 그때 보이던 데서 남은 각으로 다시 정한다. 소스가 바뀐 첫 프레임은 위의 소스 전환 섞기(1초)다. 처음부터 표시된 뼈는 첫 프레임부터 대기 자세다. 끊김에서 돌아올 때 섞던 중이면 보이던 데서 같은 길이로 다시 섞는다. 추적하지 않는 엉덩이 위치(`HipsPositionUntracked`)는 원점, 선 높이 (0, `StandbyHipsHeight`, 0)이고, 들어갈 때 1초, 돌아올 때 각과 상관없이 0.3초다. 들어가고 나올 때 모두 엉덩이 점프로 세지 않는다. 신뢰도 문턱, 가림 유지, 떨림 필터는 재는 뼈에만 건다. 클린업을 끄면 표시된 뼈는 입력 그대로(identity, 신뢰도 0)라 리타기터가 이전 회전을 유지한다. 쉬는 자세 숫자(75° `StandbyArmDownDegrees`, 1초, 0.3초)는 `MotionCleanup` 한 곳에만 있고, 선 높이 0.92 m는 리타기팅과 같이 쓰는 `MotionFrame.StandingHipsHeight`다(`StandbyHipsHeight`가 그 값을 가리킨다, 위 "코드 지도"). `MotionCleanupUntrackedTests`가 1초 섞기, 각에 맞춘 돌아오기(60\~179°, 표시가 풀린 뒤 늦게 믿는 경우 포함), 한 프레임 20° 안, 할당 없음을, `VmcUntrackedLegsTests`가 VMC 도구가 다리 추적을 켜는 순간(선 다리 → 155°)을 본다.
- **외삽하지 않는다:** 춤은 방향이 자주 바뀌어서, 직전 두 프레임의 속도로 0.5\~2초(결함 끊김의 길이)를 밀면 팔다리가 관절 한계를 넘어 엉뚱한 곳으로 간다. 그러면 돌아올 때 차이가 오히려 커진다. 유지는 틀려도 이미 본 자세라 덜 어색하고, 돌아올 때의 차이는 섞기가 흡수한다.
- **오래 끊기면(#183, 이슈 #19 결정 6 "가"):** 소스가 `Stalled`나 `Stopped`여도 클린업은 스스로 자세를 바꾸지 않고 마지막 자세를 유지한다. 운영자가 고르지 않은 동작은 송출에 나가지 않는다. 오래 굳은 아바타를 내보내지 않으려면 운영자가 콘솔의 "대기 자세"를 누른다(아래 "운영자 콘솔"). 그러면 `Standby`가 켜지고, 무대에 보이는 자세에서 대기 자세로 1초(`StandbyBlendSeconds`) 동안 smoothstep으로 섞어 넘어간다. 대기 자세는 코드에 둔 휴머노이드 자세 하나(`StandbyRotationOf`)다: 위팔 둘을 T 자세에서 75° 내린 차렷이고 나머지 뼈는 T 자세(단위 회전)다. 엉덩이는 x, z를 넘어가기 시작할 때 보인 값으로 두고, 높이는 선 자세의 높이 0.92 m(`StandbyHipsHeight`)로 다른 대기 자세 값과 같이 1초 동안 섞어 옮긴다(#196). 0.92 m는 리타기팅이 엉덩이 이동을 옮길 때 기준으로 삼는 정규화 리그의 선 엉덩이 높이(`NormalizedHumanoidRig.HipsHeight`, 아래 "리타기팅"의 "체형")다. 다리를 편 차렷은 이 높이에서 발이 바닥에 닿으므로, 웅크린 채 눌러도 편 다리가 바닥을 뚫지 않고 일어선다. 클린업은 리타기팅을 참조하지 않으므로 둘 다 `VirtualLive.Input`의 한 상수 `MotionFrame.StandingHipsHeight`를 쓴다(`MotionCleanup.StandbyHipsHeight`, `NormalizedHumanoidRig.HipsHeight`, #242). 대기 자세는 클린업 출력(끈 동안에는 입력 그대로) 위에 얹는 층이라 그 아래의 클린업은 계속 돈다. 입력이 돌아와도 풀지 않고, 운영자가 끄면 그때 클린업이 내는 자세로 1초 × 그때 보이던 대기 자세의 몫(`StandbyWeight`) 동안 섞어 돌아온다(#236). 다 넘어간 데서 끄면 1초, 반쯤 넘어간 데서 끄면 0.5초다. 섞는 도중에 되돌리면 섞인 만큼에서 거꾸로 간다(엉덩이의 목표는 처음 잡은 값 그대로). 섞는 동안은 새 프레임이 없어도 읽을 때마다 프레임(새 것이 없으면 `IsFilled`)을 내서, 끊긴 동안 눌러도 넘어간다. 무대에 아직 아무 자세도 보인 적이 없으면 섞을 것이 없어 읽기는 그대로 실패한다. 리타기터처럼 신뢰도 0인 뼈는 무대에 보인 회전을 이어 쓰고, 한 번도 보인 적 없는 뼈는 T 자세에서 섞는다. 1초면 90° 차이가 30 fps 한 프레임에 4.5° 이하다. 돌아오는 길이를 남은 몫에 비례하게 두어, 어디서 끄든 가장 가파른 곳은 다 넘어간 데서 끌 때와 같다. 무릎을 155° 굽힌 입력에서 끄면 다리가 한 프레임에 7.75° 이하로 돌아온다. `Standby`는 `Enabled`, `Smoothing`, `Reset`과 따로다. `MotionCleanupStandbyTests`가 넘어가고 돌아오는 동안 한 프레임 회전 변화 20° 이하(깊이 굽힌 무릎, 웅크림, 벌린 다리 입력에서 끌 때 포함), 반쯤 넘어간 데서 끄면 0.5초에 돌아오기, 입력이 돌아와도 유지, 끊긴 동안 넘어가기, 다 돌아온 뒤 대기 자세를 쓰지 않은 클린업과 같은 출력, 웅크린 입력에서 1초 동안 선 높이로 오르는 엉덩이(x, z는 그대로), 할당 없음을 본다. `StandbyFloorStageTests`가 웅크린 자세에서 넘어간 뒤 발 고정을 켜고 끈 두 경우 모두 두 무대 아바타의 발 뼈가 바닥 위에 있음을 본다. 대기 자세가 생기기 전과 높이·돌아오는 길이를 고치기 전의 모습은 [대기 자세 기록](Evidence/2026-12-17-standby-pose/results.md)에 있다.
- **섞기 길이:** smoothstep의 최대 기울기는 1.5/길이라서, 0.3초면 30 fps에서 90° 차이가 한 프레임에 15° 이하로 나뉜다. 그보다 길면 돌아온 뒤 아바타가 춤을 눈에 띄게 늦게 따라간다. 가림·끊김에서 돌아오기는 잠깐 붙잡은 자세에서 같은 소스의 지금 움직임으로 돌아가는 것이라 이 0.3초 하나(`BlendSeconds`)를 쓴다. 차이가 보통 작아서다. 입력을 바꿀 때, 대기 자세로 넘어갈 때, 추적하던 뼈가 추적하지 않음이 되어 대기 자세의 회전으로 갈 때는 1초다(위 "소스가 바뀌면", "오래 끊기면", ADR-0005). 대기 자세에서 돌아오기는 1초 × 남은 몫이다(#236). 대기 자세와 입력은 무릎 155°처럼 아무 두 자세만큼 멀 수 있어, 0.3초면 한 프레임 약 25.8°라 20°를 넘는다. 추적하지 않던 뼈가 다시 잴 때는 0.3초 × max(1, 각 / 90°)다(위 "추적하지 않는 뼈", ADR-0006). 쉬는 자세와 잰 값도 165°까지 멀 수 있어서다.
- **떨림:** `Smoothing`이 켜져 있으면(기본) 믿을 수 있는 뼈의 회전마다 One Euro filter를 먼저 거친 뒤 위의 가림 유지와 섞기로 간다. 직전 필터 출력과 새 회전 사이의 각도를 간격으로 나눈 각속도(°/s)를 `DerivativeCutoff`로 거르고, 컷오프를 `MinCutoff + Beta × 각속도`로 정해 그 컷오프의 비율로 직전 출력에서 새 회전 쪽으로 slerp한다. 멈춘 관절은 1 Hz 근처로 세게 거르고, 빠르게 도는 관절은 컷오프가 올라가 덜 거른다. 그래도 지연은 남는다. 기본값에서는 결함이 없어도 빠른 동작을 늦게 따라가 자세 오차가 생기고, β를 올리면 오차가 줄고 떨림이 더 남는다(수치는 [클린업 설정 비교 표](Evidence/2026-12-16-cleanup-compare/results.md)). 기본값은 `MinCutoff` 1 Hz, `Beta` 0.01 Hz/(°/s), `DerivativeCutoff` 1 Hz다(`OneEuroSettings`, 고른 근거는 #77 PR). 간격은 송신 시각(t0)의 차이를 쓴다. 읽는 때는 화면 프레임에 맞춰 들쭉날쭉하기 때문이다. t0이 앞으로 가지 않거나 0.5초 넘게 건너뛰면 읽는 시각의 차이를, 그것도 쓸 수 없으면 1/30초를 쓴다.
- **떨림 필터와 메우기:** 필터는 실제 프레임에서만 한 걸음 나아가고, 메운 프레임은 마지막 출력을 되풀이할 뿐 필터를 건드리지 않는다. 가림에서 돌아온 뼈와 끊김 뒤의 모든 뼈는 필터를 새 회전에서 다시 시작하고, 붙잡은 자세와의 차이는 0.3초 섞기가 맡는다. t0이 0.5초 넘게 건너뛴 프레임(이어진 움직임이 아님)에서도 필터를 다시 시작한다. 엉덩이 위치는 거르지 않는다. 송신기의 떨림 결함은 회전만 흔들어 위치에는 거를 떨림이 없고, 위치는 단위(m/s)가 달라 `Beta`를 따로 맞춰야 하는데 맞출 입력이 아직 없다. 위치가 떨리는 입력(카메라 추정 등)이 붙을 때 같은 필터를 위치용 설정으로 더한다.
- **끄기:** `Enabled = false`면 읽기가 `TryReadLatest` 그대로다(클린업 전 동작). Play 중에 끄면 클린업을 계속 돌리며 출력을 0.3초(`BlendSeconds`) 동안 클린업 출력에서 입력 그대로로 옮기고, 다 옮긴 뒤 붙잡은 자세를 잊는다. 끈 동안에는 신뢰도 문턱도 걸지 않는다: 리타기터는 0보다 큰 신뢰도를 모두 입히므로 0.1인 뼈도 입력 그대로 보인다(아래 "리타기팅"의 "입력이 끊기면"). 끄기는 클린업 전 입력과 비교하려는 스위치라서다. 끈 동안에도 뼈마다 문턱을 넘었는지는 따라가서, 켜면 그때 믿지 않는 뼈는 보이던 회전을 붙잡고 0.6에 닿을 때 섞어 돌아온다. 다 꺼진 동안에는 무대에 남는 자세(신뢰도 0인 뼈와 유한하지 않은 엉덩이 위치는 이전 값)만 기억한다. 켜면 그 자세를 붙잡은 자세로 이어받아, 가려진 뼈나 끊긴 입력이 돌아올 때 처음부터 켜 둔 것처럼 0.3초 동안 섞는다. 필터는 지금 입력에서 다시 시작해 입력 값에서 필터 값으로 0.3초 동안 옮긴다. 끊긴 동안 끄면 돌아온 첫 프레임이 끊김 복귀처럼 섞인다. 끈 동안 소스가 바뀌면 새 소스의 프레임이 그대로 나가 튄다. 끄기는 입력 그대로를 보는 스위치라 그것이 뜻이다(클린업이 켜져 있으면 위 "소스가 바뀌면"처럼 섞는다). 꺼 나가며 섞는 도중에 소스가 바뀌어도 섞을 자세를 잊고 새 소스를 그대로 낸다. `Smoothing = false`면 떨림 필터만 빠진다(#76의 클린업). Play 중에 끄면 필터를 계속 돌리며 출력을 0.3초 동안 필터 값에서 입력 값으로 옮기고, 다 옮긴 뒤 켜면 필터가 지금 입력에서 시작한다. 두 스위치 모두 옮기는 도중에 되돌리면 그때 섞인 만큼에서 거꾸로 옮긴다. 그래서 어느 쪽으로 언제 바꿔도 그 순간 튀지 않는다(`MotionCleanupToggleTests`, 무대에서는 measurement.md "스위치 튐").
- 시각은 `MotionClock`이다. 프레임마다 할당하지 않고, 어떤 입력에도 예외를 던지지 않는다(불변식 5). EditMode 테스트(`MotionCleanupTests`)가 가림·끊김 구간과 복귀에서 30 fps 한 프레임의 회전 변화가 20°를 넘지 않는지 본다. `MotionCleanupSmoothingTests`가 떨림이 줄고 360 °/s 회전을 2프레임 안에서 따라오는지, 메우기와 함께 돌 때 튀지 않는지 본다.

## 리타기팅

`VirtualLive.Retarget` 어셈블리가 표준 모션 프레임을 체형이 다른 아바타들에 같은 프레임 안에서 입힌다. Unity Humanoid의 근육 공간(`HumanPose`)을 거친다.

- `NormalizedHumanoidRig`: 숨은 휴머노이드 뼈대. 기준 자세가 표준 프레임의 T자세(모든 뼈 identity, +Z 정면, 미터)라서, 표준 프레임의 정규화 로컬 회전을 그대로 `localRotation`에 넣으면 그 자세가 된다. 런타임에 `AvatarBuilder.BuildHumanAvatar`로 Humanoid `Avatar`를 만들고 `HumanPoseHandler`로 `HumanPose`를 읽는다. 비율은 키 약 1.7 m의 성인(엉덩이 0.92 m, 발목 0.08 m, 다리 0.84 m)이다. 이 리그의 다리가 원본 다리다(아래 "체형", "발 고정"). 손가락, 눈, 턱은 없다.
- `HumanoidRetargeter`(`[DefaultExecutionOrder(100)]`): `Update`에서 클린업을 거쳐(위 "클린업") 새 프레임을 읽어 리그에 쓰고, 리그의 `HumanPose`를 목표마다 `HumanPoseHandler.SetHumanPose`로 넣는다. 모든 목표에 넣은 뒤 t2를 찍는다(`LastRetargetTime`). 목표는 `AddTarget(Animator)` 또는 `AddTarget(Avatar, 루트)`로 넣는다. `Update` 한 번 전체(클린업 읽기, 리그, `GetHumanPose`, 목표마다 `SetHumanPose`, 손 위치, 엉덩이 보정)는 할당하지 않는다. `RetargetAllocationTests`가 무대의 두 VRM 아바타에 웹캠 자세 다섯을 돌려 넣으며 `Update`마다 GC.Alloc 기록으로 잰다(#245).
- **체형:** 근육 값은 뼈 축과 기준 자세에 상관없다. 엉덩이 위치는 캐릭터별 보정(#206)으로 둔다. `AvatarCalibration`이 아바타의 T자세 엉덩이 높이와 발목 높이(밑창 포함, 두 발 평균)를 루트 공간에서 담고, 무대는 불러올 때 한 번 UniVRM 컨트롤 리그의 T자세 값(`FootLockCorrection.Calibrate`)으로 정해 `AddTarget(Animator, 루트, 보정)`에 넣는다. 무대의 두 아바타는 엉덩이 A 0.895 m, C 1.027 m, 발목 A 0.086 m, C 0.130 m, 다리(엉덩이 − 발목) 0.809 m, 0.897 m로 원본 다리(0.84 m) 대비 0.963배, 1.068배다. 리타기터는 근육 자세를 넣은 뒤 보정한 목표의 엉덩이 뼈를 `발목 높이 + (원본 엉덩이 높이 − 원본 바닥 − 0.08) × 비율`, 수평은 `원본 × 비율`에 직접 둔다(`AvatarCalibration.HipsFrom`). 원본 바닥은 아래 "발 고정"의 `SourceFootContact.FloorOffset`이다. 그래서 원본 발이 바닥에 서면 아바타 발목이 제 T자세 높이에 온다. 보정이 없거나 쓸 수 없는 목표(다리 0.1 m 미만, 뼈 없음)는 근육 공간의 몸 위치(질량 중심)를 human scale로 옮긴다(보정 전후는 [캐릭터별 보정 전후](Evidence/2026-12-18-foot-calibration/results.md)). 루트에 균일 스케일을 걸어도 루트 공간에서 옮기므로 그대로 따른다(`RetargetTests`의 0.85배 리그).
- **원본 바닥:** 표준 프레임에는 연기자의 키도 다리 길이도 없다. 기본 클립의 연기자는 엉덩이에서 발목까지가 리그와 달라(BVH 뼈대로 허벅지+정강이 0.80 m, 리그 0.79 m) 리그에 입힌 원본 발목이 디딜 때 T자세보다 2.7 cm 떠 있다. `SourceFootContact`가 느린 원본 발 중 낮은 쪽의 높이를 2초 시간 상수로 따라가 이 높이(원본 바닥)를 잡고, 디딤 판정과 엉덩이 높이에서 뺀다. 처음은 0이고, 바닥에서 다리 길이의 7%(5.9 cm) 넘게 뜬 발은 보지 않으며, 한계는 다리 길이의 ±10%다. 입력을 바꿔도 지우지 않고 2초에 걸쳐 새 연기자로 옮긴다(엉덩이가 한 번에 뛰지 않게). 입력 어댑터가 연기자 치수를 넘기는 길도 있지만(BVH 스트림에는 뼈대가 있다) 디렉터가 받는 원격 포즈 패킷에 실을 칸이 없어 와이어 형식을 바꿔야 하므로 쓰지 않았다(PR #210 "판단이 필요한 점").
- **위치:** 엉덩이의 수평 위치는 그대로 옮긴다. 연기자 공간의 원점이 각 아바타 루트(무대의 자리)다. 짧은 클립은 뒤쪽(z = -1.9 m)에 서 있다가 약 12초에 무대 가운데로 걸어 나온다.
- **UniVRM:** `Vrm10.LoadPathAsync`의 기본값은 컨트롤 리그를 만든다. 컨트롤 리그가 생기면 `Animator.avatar`가 정규화된 컨트롤 리그 뼈로 바뀌고, `Vrm10Instance`가 `LateUpdate`(실행 순서 11000)에서 컨트롤 리그의 자세를 실제 뼈로 옮긴다. 런타임은 처음 읽을 때 만들어지므로 `StageBootstrap`은 `Vrm10Instance.Runtime`을 먼저 읽은 뒤 `Animator`를 목표로 넣는다. 그래서 리타기팅은 컨트롤 리그를 움직이고, 실제 뼈는 같은 프레임의 `LateUpdate`에서 확정된다(불변식 3).
- **입력이 끊기면:** 클린업이 켜져 있으면 0.1초 뒤부터 매 `Update`에 메운 프레임(마지막 자세)을 입히고, 입력이 돌아오면 0.3초 동안 섞어 넘어간다. 소스가 `Stalled`나 `Stopped`여도 마지막 자세를 유지하고 대기 자세로 넘어가지 않는다(위 "클린업"). 클린업을 끄면 새 프레임이 없을 때 목표를 건드리지 않아 마지막 자세가 남고, 돌아오는 프레임을 그대로 입힌다(불변식 5). 어느 쪽이든 신뢰도가 0 이하이거나 회전이 유한하지 않은 뼈는 리그의 이전 회전을, 유한하지 않은 엉덩이 위치는 이전 위치를 유지한다. 리타기터의 이 규칙은 쓸 수 없는 값을 거르는 것이고 신뢰도 문턱이 아니다(#165). 믿을지는 클린업이 정한다(위 "클린업"의 "신뢰도 문턱"). 클린업이 켜져 있으면 문턱 아래 뼈는 이미 붙잡힌 값(마지막으로 믿은 신뢰도, 0보다 크다)이나 한 번도 믿지 않은 뼈의 신뢰도 0으로 오므로, 두 규칙이 어긋나지 않는다. 클린업을 끄면 0보다 큰 신뢰도는 낮아도 입힌다. 다른 곳에서 파괴된 목표는 빠진다.
- **발 고정:** `FootLock`(이 어셈블리, Transform만 다룬다)이 보정 단계에서 실제 뼈를 고친다. 무대에서는 `VirtualLive.Stage`의 `FootLockCorrection`이 아바타마다 하나씩 만들어 돌리고, 발목의 기준 높이는 UniVRM 컨트롤 리그가 불러올 때 적어 둔 T자세 값(`Vrm10ControlBone.InitialTargetGlobalPosition`)이다.
  - 땅에 닿음(원본 기준, #206): 디딤은 아바타가 아니라 원본에서 한 번 정한다. 리타기터가 프레임을 리그에 쓴 뒤 `SourceFootContact`(`HumanoidRetargeter.FootContact`)가 리그의 두 발목을 읽는다. 높이(T자세 발목 위, 원본 바닥을 뺀 값)와 평활한 수평 속도(시간 상수 0.06초, 프레임의 t0 간격)를 원본 다리 길이 0.84 m로 나눈다. 높이 0.008 다리(0.67 cm) 아래이고 속도 0.36 다리/초(0.3 m/s) 아래면 디디고, 0.012 다리(1.0 cm) 넘게 오르거나 0.72 다리/초(0.6 m/s)를 넘거나 디딘 곳에서 0.14 다리(12 cm) 넘게 밀리면 뗀다(`FootContactSettings`). 두 아바타의 `FootLock.Contact`가 같은 판정을 읽으므로 같은 발을 같은 때 딛고 뗀다. 아바타 쪽 높이·속도·밀림 문턱(`FootLockSettings`의 판정 값)은 판정이 없는 `FootLock`만 쓴다. 다 풀린 뒤에만 다시 디디는 것은 아바타마다 그대로다.
  - 문턱의 근거: 결함 없는 기본 클립에서 느린 원본 발목(원본 바닥 위)은 발바닥이 닿은 무리가 −1\~+0.5 cm, 뒤꿈치를 들며 구르는 무리가 +1\~3 cm, 발끝으로 선 무리가 +5.5\~7.5 cm에 모인다. 디딤 0.67 cm는 첫 무리만 잡는다. 뗌 1.0 cm는 발을 들기 시작한 첫 프레임에 뗀다. 더 높으면 원본보다 아바타 발목이 먼저 올라 고정한 발이 뜬다. 그래서 구르는 동안과 발끝으로 선 발은 고정하지 않는다. 디딘 비율과 문턱을 높여 본 값은 [캐릭터별 보정 전후](Evidence/2026-12-18-foot-calibration/results.md)에 있다.
  - 끊김과 경계: 메운 프레임은 판정을 그대로 둔다. 엉덩이 점프(`MotionCleanup.IsHipsJump`, 클립 경계 #205), 0.25초 넘는 t0 틈, 유한하지 않은 자세는 두 발을 떼고 다음 프레임부터 다시 본다.
  - 발 높이를 모르는 입력: 다리(허벅지, 정강이, 발)의 신뢰도가 하나라도 0이면(다리를 보내지 않는 입력. 웹캠 어댑터는 다리를 identity, 신뢰도 0, 추적하지 않음으로 보내고 클린업이 대기 자세의 선 다리를 신뢰도 1로 채운다. 그래서 클린업을 켜면 판정하고 끄면 쉰다, ADR-0005) 판정이 `Known` 거짓이 되어 고정을 쉰다. 디딘 발은 떼고 새로 디디지 않는다. 엉덩이 높이는 원본 바닥을 그대로 둔 채 옮긴다. 입력 어댑터 공통 코드는 바뀌지 않는다(불변식 1). 원본 리그는 모든 입력이 거치는 곳이다.
  - 고정: 디딘 곳의 수평 위치, 바닥(기준 높이)에 발목을 둔다. 두 뼈 IK(허벅지, 정강이)로 무릎을 지금 굽은 평면 안에서 굽히고, 발의 회전은 애니메이션 그대로 둔다. 편 다리로도 닿지 않으면 엉덩이를 내린다(최대 5 cm, 0.3 m/s). 디디지 않은 발은 원래 궤적을 따르되 바닥 아래로 내려가지 않는다.
  - 섞기: 디딜 때 0.15초에 걸쳐 고정 위치로 간다. 뗄 때는 원래 궤적에 그때의 차이를 더하고 그 차이를 0.15초 이상, 0.5 m/s 이하로 줄인다. 그래서 빨리 움직이는 발(발차기, 끊김에서 돌아오는 섞기)도 원래 움직임보다 프레임당 1.7 cm 넘게 더 움직이지 않는다. 켜고 끄기는 보정 전체를 0.3초(`FootLock.SwitchSeconds`)에 걸쳐 한 번만 섞는다. 섞기는 Play 중에 바꿀 때만 돈다. 처음 상태는 첫 `Apply`의 `Enabled` 그대로라, 꺼진 채로 세운 무대는 첫 프레임부터 다리를 건드리지 않는다. 끄는 동안은 새로 디디지 않고 디딘 발은 평소 뗌 판정대로 두며, 켜는 첫 프레임에 디딘 발은 바로 다 고정해 켜기 섞기만 들어오는 몫을 맡는다. 켜기 섞기가 디딤·뗌 섞기(0.15초)와 겹치면 다리 IK로 무릎이 한 프레임에 3 cm 가까이 움직이기 때문이다(measurement.md "스위치 튐").
  - UniVRM이 매 프레임 `LateUpdate`(11000)에서 엉덩이 위치와 모든 휴먼 뼈 회전을 컨트롤 리그에서 다시 쓰므로 보정은 쌓이지 않는다. 프레임마다 할당이 없고, 유한하지 않은 값이면 다리 뼈를 건드리지 않는다(불변식 5). 그때 디딤은 풀지만 엉덩이 내림은 남겨 두어 그 프레임에도 엉덩이를 내린 채로 두고(엉덩이 위치가 유한할 때), 다음 프레임부터 0.3 m/s로 옮겨 간다. 끈 뒤 남은 엉덩이 내림도 같은 속도로 0까지 옮긴다(한 번에 튀어 오르지 않게, #91·#93).
  - 전후 수치와 그림은 [발 고정 전후](Evidence/2026-12-16-foot-lock/results.md)(#86)와 [캐릭터별 보정 전후](Evidence/2026-12-18-foot-calibration/results.md)(#206)에 있다. 재는 법은 [measurement.md](Guides/measurement.md) "보정 비교".
- **손 위치(#231):** 근육 자세를 넣은 뒤, 원본 손이 원본 얼굴 옆에 있으면 아바타 손도 제 얼굴 옆에 둔다(`HandPlacement`, `HumanoidRetargeter.PlaceHands`, 기본 켬, 모든 입력). 뼈 방향만 옮기면 손목은 아바타 어깨에서 원본 팔 방향을 따라간 곳에 놓인다. 그런데 무대 아바타는 어깨에 비해 머리가 크고 턱이 어깨 관절에 가깝다. 머리 반폭은 A 0.101 m로 어깨 관절(±0.079 m)보다 넓고, C 0.104 m로 어깨 관절(±0.132 m)의 0.79배다. 원본 리그는 0.47배다(머리 반폭 0.08, 어깨 관절 ±0.17 m). 턱은 어깨 관절에서 A 6.3 cm, C 7.2 cm 위다(머리 뼈의 높이에서 아래 "머리 크기"의 턱 아래 거리를 뺀 값). 원본 리그는 11 cm다(머리 뼈 1.52 − 턱 0.05 − 어깨 관절 1.36 m). 그래서 사람이 손목을 어깨 바깥, 턱 아래에 두고 손을 세운 자세도 방향만 옮기면 아바타에서는 손가락이 턱과 뺨을 가린다.
  - 머리 크기: 무대가 불러올 때 한 번, T자세에서 메시의 정점 중 머리 뼈에 가장 크게 묶인 것(얼굴과 머리에 붙은 머리카락, 제 뼈가 있는 머리카락은 빼고)으로 잰다(`AvatarHeadMeasure` → `HeadShape`, 머리 뼈에서 옆 반폭·아래·위, 루트 공간). A는 반폭 0.101, 아래 0.034, 위 0.207 m, C는 0.104, 0.061, 0.206 m다. 원본 리그의 머리는 키 1.7 m 성인으로 정한 값(반폭 0.08, 턱 0.05 아래, 정수리 0.18 위, `HeadShape.Source`)이다. `AddTarget(Animator, 루트, 보정, 머리)`로 넣은 목표만 옮긴다.
  - 간격: 몸의 틀은 어깨선(두 위팔 관절)과 엉덩이 → 목을 그에 수직으로 세운 위 방향이다. 손의 점(손목, 가운데, 손끝)마다 제 쪽 얼굴 가장자리 밖으로 떨어진 옆 거리를 잰다. 아바타 쪽은 머리 높이(턱\~정수리)에서 벗어난 점을 5 cm에 걸쳐 빼 나가, 머리 높이에 없는 손은 옮기지 않는다. 원본 쪽은 턱 아래로 벗어난 점을 5 cm에 걸쳐 얼굴에서 먼 것으로 친다(목이 짧은 아바타에서는 사람의 턱 아래 손도 턱에 온다). 정수리 위의 점은 옆 거리 그대로다. 머리 위에서 모은 손은 얼굴을 비켜 있지 않으므로, 머리가 큰 아바타의 손이 정수리에 걸려도 벌리지 않는다(#227 "머리 위" 자세). 원본은 손바닥만 잰다(손목에서 손등 마디까지 0.09 m, 리그에 손가락이 없다). 웹캠의 손은 아래팔 방향을 이어(아래 "웹캠 어댑터"의 "손") 원본 손 방향이 가장 덜 믿을 만해서다. 아바타는 손가락 끝(가운뎃손가락 끝 마디에서 한 마디 더)까지 잰다.
  - 옮김: 원본 손바닥이 얼굴에서 g만큼 떨어져 있으면 아바타 손은 min(g × 팔 길이 비, 0.06 m)만큼 떨어지게, 손목을 어깨선 따라 밖으로 옮기고 팔꿈치는 두 뼈 IK(지금 굽은 평면, 발 고정과 같은 풀이)로 푼다. 머리 옆으로 든 손목을 밖으로 옮기면 이 IK가 팔 전체를 어깨를 축으로 돌려 팔꿈치가 몸 쪽으로 내려오므로(위팔 벌림이 줄어듦), 그다음 줄어든 벌림(몸 정면 평면에서 잰 각)만큼 팔 전체를 어깨에서 몸의 앞뒤 축으로 밖으로 돌린다. 이 돌림은 어깨보다 바깥의 손목을 올리므로 손목 높이가 1 cm 바뀌는 데서 멈춘다(#272). 위팔이 앞뒤로 뻗어 몸 정면에 위팔 길이의 0.25배도 비치지 않으면 돌리지 않는다. 손은 로컬 회전을 지켜 아래팔과 함께 돈다. IK와 돌림 뒤 손끝이 손목보다 더 나가므로 가장 모자란 점으로 한 번 더 할선법을 써서 맞춘다. 다시 풀 때는 근육 자세의 팔로 되돌린 뒤 푼다. 이미 그만큼 떨어진 손, 원본 손이 얼굴을 가리거나 건너간 때(g ≤ 0), 머리 높이에 없는 손은 그대로다. g가 0\~2 cm일 때는 옮김을 그 비율만큼만 한다. 한 손목은 어깨선 따라 많아야 0.15 m 옮기고, 옮김은 원본 시간(t0)으로 0.5 m/s보다 빨리 바뀌지 않는다(발 고정의 뗌 섞기와 같은 속도, 첫 프레임과 0.25초 넘는 틈 뒤에는 한 번에). 손이 얼굴 앞을 빠르게 지나갈 때 한 프레임에 밖으로 튀었다 돌아오지 않게 하려는 것이다.
  - 컨트롤 리그를 움직이므로 실제 뼈는 같은 프레임의 `LateUpdate`에서 확정된다. 보정 단계(발 고정)는 다리만 만진다. `LastFrame`(VMC 출력, 원격 포즈 패킷)은 원본 회전 그대로라 이 옮김이 들어가지 않는다. 받는 무대가 제 아바타에서 다시 한다. 프레임마다 할당이 없고, 머리 크기나 뼈가 없거나 값이 유한하지 않으면 팔을 건드리지 않는다(불변식 5). 켜고 끄기는 섞지 않는다(다음에 입히는 프레임부터).
  - 수치: 웹캠 테이크와 합성 자세, 기본 BVH 클립에서 잰 가림 비율, 간격, 옮긴 거리는 [손 위치 기록](Evidence/2026-12-18-hand-placement/results.md)에 있다. 최대 간격 6 cm는 PR #232에서 사람이 정했다(모든 입력에 적용). 위팔 벌림을 되돌리기 전후는 [위팔 벌림 기록](Evidence/2026-12-21-hand-placement-upper-arm/results.md)에 있다.
- **오차:** `RetargetTests`가 짧은 클립 64프레임(1초마다)에서 주요 뼈 9개(엉덩이→목, 위·아래팔, 허벅지, 정강이)의 방향을 BVH 원본 관절 위치로 계산한 방향과 비교한다. 허용 오차는 최대 20°, 평균 5°이고 결과는 README "잰 것"의 "리타기팅 방향 오차"다. 최대는 근육 공간의 관절 한계와 아바타마다 다른 기준 자세가 만든다. 이 값은 손 위치(위)를 끄고 잰다. 켜면 머리 높이의 손을 얼굴 옆으로 옮겨 최대가 20°를 넘으므로 테스트는 평균만 본다([손 위치 기록](Evidence/2026-12-18-hand-placement/results.md)). 같은 테스트가 낮은 쪽 발목 높이를 T자세와 비교한다(리타기팅만 보려고 발 고정을 끄고 잰다). 프레임이 1초 간격이라 원본 바닥(위 "원본 바닥")을 배우지 않으므로 캐릭터별 보정만 들어간 값이고, 모든 프레임의 중앙값 허용치는 5 cm다. 이 중앙값과 원본 바닥까지 들어간 접지 구간의 값은 [캐릭터별 보정 전후](Evidence/2026-12-18-foot-calibration/results.md)에 있다.

## 표정

`VirtualLive.Stage`의 `StageFaceExpressions`(`[DefaultExecutionOrder(200)]`)가 리타기터가 입힌 프레임(`HumanoidRetargeter.LastFrame`)의 얼굴(`Face`)을 두 아바타의 VRM 1.0 표정과 시선으로 옮긴다(이슈 #21 결정 2 "가"). `StageBootstrap`이 같은 GameObject에 붙이고(`Face`) `Build`에서 아바타를 넣는다. 리타기팅(`Update` 100) 다음 `Update`에서 가중치를 정하고, UniVRM이 같은 프레임의 `LateUpdate`(11000)에서 입힌다. 입력 어댑터와 클린업은 표정 단계를 모른다(불변식 1).

- **표(`FaceExpressionMap`, 한곳):** 블렌드셰이프 자리는 표준 프레임의 ARKit 서수 순(위 "표준 모션 프레임")이고, 이름으로 `FaceFrame.Slot`에서 찾는다. 값은 0\~1로 자르고 유한하지 않으면 0이다.

| VRM 1.0 프리셋 | ARKit 블렌드셰이프 | 처리 |
| --- | --- | --- |
| `blinkLeft`, `blinkRight` | `eyeBlinkLeft`, `eyeBlinkRight` | 웃음(`happy`)만큼 줄인다. 두 아바타의 웃음 표정은 눈을 감기므로 겹쳐 감기지 않게 한다 |
| `aa` | `jawOpen` | 입 모양 다섯의 합이 1을 넘으면 비율대로 줄인다 |
| `ih` | `mouthStretchLeft/Right` 평균 | 같다 |
| `ou` | `mouthPucker` | 같다 |
| `ee` | `mouthLowerDownLeft/Right` 평균 | 같다 |
| `oh` | `mouthFunnel` | 같다 |
| `happy` | `mouthSmileLeft/Right` 평균 | 감정 넷은 0.2\~0.8을 0\~1로 늘린다(쉬는 얼굴의 약한 값은 버린다) |
| `angry` | `browDownLeft/Right` 평균 | 같다 |
| `sad` | `mouthFrownLeft/Right` 평균 | 같다 |
| `surprised` | `browInnerUp` | 같다 |
| 시선(LookAt) | `Face.Gaze` | 머리 공간 방향을 yaw(아바타 오른쪽 +)·pitch(아래 +)로 바꿔 `SetYawPitchManually`로 넣는다. 두 아바타는 눈 뼈로 보는 VRM이라 `look*` 표정이 없다 |

- **두 무대 아바타:** VRM 0.x를 1.0으로 바꿔 불러온 표정이 `neutral`, `aa`, `ih`, `ou`, `ee`, `oh`, `blink`, `blinkLeft`, `blinkRight`, `happy`(Joy), `angry`, `sad`(Sorrow), `relaxed`(Fun), `surprised`(이름 Surprised)다. 표의 11개를 모두 가진다. 아바타에 없는 프리셋은 넣을 때 한 번 찾아 건너뛴다.
- **좌우:** 프레임의 `Left`/`Right` 블렌드셰이프는 아바타 쪽이다(웹캠 어댑터의 거울 처리 뒤, 위 "웹캠 어댑터"). 추적기의 `Left`가 사람의 왼쪽이라는 가정은 실제 카메라로 따로 확인하지 않았다. 실제 카메라를 쓴 이슈 #167(환경)과 #171(실제 얼굴)의 결과에 한쪽 눈만 감은 기록이 없다. 화면에서 얼굴만 좌우가 바뀌어 보이면 `FaceExpressionMap.SwapSides` 하나를 바꾼다. 눈 깜박임 좌우와 시선의 옆 부호를 함께 바꾸고, 다른 곳은 좌우를 읽지 않는다.
- **얼굴이 사라지면:** 새로 입힌 프레임 중 메운 것이 아니고(`IsFilled` false) `HasData`가 true인 프레임만 얼굴로 친다. 마지막 얼굴 뒤 0.25초(`HoldSeconds`) 동안 그 표정을 붙잡고, 그 뒤 0.3초(`BlendSeconds`)에 걸쳐 무표정(가중치 0, 시선 정면)으로 옮긴다. 얼굴 없는 프레임, 클린업이 메운 프레임, 입력이 멈춰 새 프레임이 없는 경우가 모두 같다. 얼굴이 돌아오면 0.3초에 걸쳐 섞여 들어온다(`Presence` 0→1, 가중치 = 표 값 × `Presence`).
- **얼굴 없는 입력:** 얼굴을 한 번도 보지 않았으면 표정과 시선을 건드리지 않는다. 무표정까지 다 옮긴 뒤에도 0을 한 번 쓰고 손을 뗀다. 그래서 BVH, MVN, VMC 입력에서는 표정 가중치가 다른 것이 준 값 그대로 남는다.
- **한계(프리셋으로 줄여 잃는 것):** ARKit 52개 중 16개만 표에 쓴다(시선은 어댑터가 `eyeLook*` 8개로 만든 `Gaze`). 눈썹 좌우 차이, 한쪽 웃음, 볼 부풀림, 코 찡그림, 혀, 입술 말기·누르기 같은 셰이프는 버리고, 눈 크게 뜨기(`eyeWide`)와 실눈(`eyeSquint`)도 쓰지 않는다. 감정은 근육 하나로 고른 근사라 "눈썹을 내림 = 화남"처럼 뜻이 넘겨짚어진다. `relaxed`와 `neutral`은 쓰지 않는다. 입 모양은 다섯 모음의 섞기라 실제 입 모양과 같지 않다. 감정 프리셋은 아바타마다 입과 눈도 함께 바꾸므로(두 아바타의 웃음은 눈을 감는다) 입 모양·깜박임과 섞일 때 아바타마다 다르게 보인다. 머리 회전(`HeadRotation`)은 이 단계가 쓰지 않는다(웹캠 어댑터가 `Neck`·`Head` 뼈로 싣는다).
- **예외와 할당:** 프레임마다 할당과 예외가 없다(불변식 5, `StageFaceExpressionTests`가 입히는 틱과 섞어 빠지는 틱을 본다). 표정 키는 아바타를 넣을 때 한 번 만들고, 파괴된 아바타는 빠진다.

## 송출

`VirtualLive.Output` 어셈블리가 무대 카메라를 Syphon으로 OBS에 보내고, 화면 오른쪽 위 구석에 지연을 표시한다. `StageOutput`(`[DefaultExecutionOrder(12000)]`, 보정과 카메라 다음) 하나가 둘을 맡고, `StageBootstrap`, `HumanoidRetargeter`와 같은 GameObject에 붙는다. 무대가 입힌 자세를 VMC로 보내는 일은 같은 어셈블리의 다른 컴포넌트가 맡는다(아래 "VMC 출력").

- **보내는 카메라:** `SourceCamera`를 비우면(기본) 무대가 `Ready`가 된 뒤 `StageCameraDirector.OutputCamera`를 쓴다. 무대를 다시 만들어 카메라가 바뀌면 Syphon 서버를 새로 연다. 무대가 준비되지 않았으면 보내지 않는다.
- **Syphon:** 자식 GameObject의 KlakSyphon `SyphonServer`가 카메라 캡처(`CaptureMethod.Camera`)로 보낸다. 서버 이름은 기본 `VirtualLive Stage`이고 OBS의 Syphon 소스 목록에는 `[앱 이름] VirtualLive Stage`로 보인다(에디터에서는 앱 이름이 `Unity`). 해상도는 Syphon 서버를 열 때 카메라의 픽셀 크기(게임 창이나 플레이어 창)로 고정된다. 그 뒤 창 크기를 바꿔도 서버를 다시 열기 전까지는 그대로다. macOS가 아니면 경고 한 번을 찍고 보내지 않는다. 블릿 셰이더는 장면에 넣은 `SyphonResources`에서 오고, 없으면 셰이더 이름으로 찾는다(에디터만 확실하다).
- **보내는 그림:** 카메라 그림만 보낸다(깨끗한 프로그램 화면). 지연 표시와 운영자 콘솔은 카메라 위에 그리는 화면 UI라서 Unity 창에는 보이고 Syphon 화면에는 없다. 시청자에게 나가는 화면에 운영 정보와 버튼을 섞지 않으려는 것이다.
- **t4:** `RenderPipelineManager.endCameraRendering`에서 보내는 카메라의 그 프레임 첫 렌더가 끝날 때 `MotionClock`으로 찍는다. 이 Unity 프레임에 리타기터가 새 프레임을 입혔고(`LastAppliedUnityFrame`) 그 프레임이 클린업이 메운 것이 아니면(`LastFrame.IsFilled`) t4 − t1(`LastFrame.ReceiveTime`)이 표본 하나다. 정의와 한계는 [measurement.md](Guides/measurement.md) "지연 표시"에 있다.
- **지연 표시:** `LatencyWindow`가 최근 2초 표본의 평균과 최대를 낸다(고정 크기 링 버퍼, 할당 없음). `LatencyOverlay`(UI Toolkit `UIDocument`)가 0.25초마다 "평균", "최대"를 ms로 보인다. 최근 2초에 표본이 없으면(입력이 끊김) 값 대신 "—"를 흐린 색으로 보인다. 다른 기능은 없다([ADR-0002](Decisions/0002-visual-quality-budget.md)).
- **UI 테마:** `Assets/VirtualLive/UI/Resources/VirtualLiveUI/`의 `Theme.tss`가 `Tokens.uss`(색, 간격, 글자 크기 변수와 Noto Sans KR)와 `Components.uss`(부품과 지연 표시)를 불러온다. 색과 간격은 `Tokens.uss`의 `--vl-*` 변수에만 둔다. 운영자 콘솔도 같은 테마를 쓴다(아래 "운영자 콘솔"). 크기는 1080p 기준 px이고 `PanelSettings`가 화면 높이에 맞춰 늘리고 줄인다.
- **입력이 끊기면:** 메운 프레임은 표본이 아니라서 표본이 쌓이지 않을 뿐 예외는 없다. Syphon은 마지막 자세를 그린 무대를 계속 보낸다(불변식 5).

### VMC 출력

`VmcMotionOutput`(`[DefaultExecutionOrder(12100)]`, `StageOutput` 다음)이 무대가 입힌 자세를 VMC(OSC 1.0 over UDP)로 보내, VMC를 받는 다른 도구가 이 파이프라인의 출력을 쓸 수 있게 한다(#159). `HumanoidRetargeter`와 같은 GameObject에 붙이거나 `Retargeter`로 정한다. 무대 코드와 입력 코드는 이 컴포넌트를 모른다. 장면에는 붙어 있지 않고, `run_demo.py --vmc-out [HOST:]PORT`가 무대가 준비된 뒤 `unity command script eval`로 무대 GameObject에 붙여 켠다(기본 `127.0.0.1:39540`, 무대가 VMC를 받는 39539의 한 칸 옆. Play를 끄면 사라진다, #161).

- **켜기:** 기본은 꺼져 있다(`Sending`). 켜면 `Host`:`Port`(기본 `127.0.0.1`:39539, IPv4 주소만)로 보낸다. 주소나 포트를 바꾸면 다음 `LateUpdate`에서 소켓을 다시 연다. IPv4 주소가 아니거나 포트가 범위 밖이면 그 값마다 경고 한 번을 찍고 보내지 않는다.
- **보내는 프레임(이슈 #37 결정 4 "가"):** `HumanoidRetargeter.LastFrame`, 곧 클린업을 지난 표준 프레임을 리타기터가 새 프레임을 입힌 Unity 프레임(`LastAppliedUnityFrame`)마다 한 번 보낸다. 메운 프레임(`IsFilled`)도 보내서, 받는 도구에서도 입력이 끊긴 동안 마지막 자세가 남는다. 아바타별 보정(발 고정)과 UniVRM 뒤의 실제 뼈가 아니라 그 앞의 표준 프레임이다.
- **메시지:** 프레임마다 이 순서로 `/VMC/Ext/OK 1`, `/VMC/Ext/T`(이 컴포넌트가 처음 보낸 때부터 지난 초, `MotionClock`), `/VMC/Ext/Root/Pos "root"`(원점, identity), 신뢰도가 0보다 큰 뼈마다 `HumanBodyBones` 번호 순으로 `/VMC/Ext/Bone/Pos`(이름, 위치 3, 회전 x y z w)를 보낸다. VMC에는 신뢰도 칸이 없어서 신뢰도 0인 뼈와 회전을 쓸 수 없는 뼈(0, NaN)는 뺀다. 이 메시지들을 OSC 번들(시각 태그 1 = 바로)에 차례로 담고 번들 하나가 1500바이트를 넘지 않게 나눈다. 리그 뼈 22개면 번들 2개, 55개를 모두 보내면 번들 4개다. OSC 쓰기는 VMC 어댑터의 `OscWriter`다(위 "VMC 어댑터").
- **회전과 위치(이슈 #37 결정 2 "가"):** 송신 모델은 리타기터의 정규화 리그다. 그 뼈는 T자세에서 모두 identity이고 Transform 부모가 휴머노이드 부모라서, 표준 프레임의 정규화 로컬 회전(정규화한 값)을 그대로 `Bone/Pos` 회전으로 보낸다. Hips의 위치는 프레임의 Hips 위치(미터, 루트가 원점이라 로컬과 같다. 유한하지 않으면 마지막 유한 값)이고, 다른 뼈의 위치는 정규화 리그의 T자세 로컬 위치(리그 밖 뼈는 0)다. 그래서 이 출력을 VMC 어댑터로 받으면 같은 자세가 된다(`VmcMotionOutputTests`, 리그 뼈 22개 0.01° 안, Hips 위치 0.1 mm 안).
- **표정:** `/VMC/Ext/Blend/Val`과 `Blend/Apply`는 보내지 않는다(이슈 #37에서 범위 밖으로 정함). 프레임의 얼굴 칸은 VMC로 나가지 않는다.
- **자기에게 보내기:** 무대의 입력(`HumanoidRetargeter.Source`)이 이 기기의 UDP 포트에서 받는 입력(`IUdpMotionSource`, 아래 "UDP 수신 공통")이고 그 포트가 보낼 포트와 같으며 보낼 주소가 이 기기(루프백, 0.0.0.0, 이 기기 네트워크 인터페이스의 주소)이면, 무대가 자기 출력을 다시 받게 된다. 그동안은 보내지 않고(`IsSelfLoop`), 그런 상태가 시작될 때 경고 한 번을 찍는다. 다른 포트로 바꾸면 다시 보낸다. 이 검사는 입력에 포트만 묻고 어댑터 타입을 모른다(#281). 그래서 VMC 어댑터뿐 아니라 같은 포트에서 받는 어느 UDP 어댑터로도 보내지 않는다.
- **소켓, 예외, 할당:** 소켓은 블록하지 않고 받는 쪽 주소에 connect한 UDP다. 보내기는 `SocketError`를 돌려주는 오버로드라 받는 쪽이 없어도(ICMP 거부) 예외 없이 `SendErrorCount`만 늘고, 그 데이터그램은 버린다. OSC 버퍼와 데이터그램 버퍼, 뼈 이름과 메시지 크기는 미리 만들어 한 프레임 보내기가 할당하지 않는다(불변식 5, `VmcMotionOutputTests`). 끄거나 컴포넌트가 꺼지거나 파괴되면 소켓을 닫는다.

## 운영자 콘솔

`VirtualLive.Console` 어셈블리의 `OperatorConsole`이 Play 중 Unity 창 왼쪽 위에 콘솔을 띄운다. 무대 GameObject에 붙고 같은 GameObject의 `StageBootstrap`을 읽고 움직인다. UI Toolkit `UIDocument`(자식 GameObject)와 자기 `PanelSettings`(지연 표시 위, 1080p 기준)를 쓰고 테마는 지연 표시와 같다(위 "송출"의 "UI 테마"). 콘솔의 부품 스타일(`.vl-console`, `.vl-section`, `.vl-button`, 소스 상태 색)도 `Components.uss`에 있고 값은 `Tokens.uss` 변수만 쓴다.

- **안내 띠(`GuideSection`, #220):** 콘솔의 첫 칸이고 평소에는 숨어 있다. `run_demo.py --guide`가 무대가 준비된 뒤 `unity command script eval`로 `Begin(단계 시작 초, 단계 글, 대본 길이, 첫 단계의 벽시계 시각(Unix ms))`을 한 번 부르면 나타난다. 그 뒤로는 칸이 제 시계(`DateTime.UtcNow`)로 매 프레임 센다. 두 줄이다: 지금 할 동작(`3/7  한 팔 옆으로 화면 밖`)과 남은 시간, 다음 동작과 그때까지 남은 초(올림). 첫 단계 전에는 "곧 시작", 대본 길이가 지나면 "안내 끝"이다. 다음 동작이 3초 안이면 띠가 경고색(`vl-guide--soon`)이 된다. 칸 제목을 숨기고 두 줄로 둔 것은 콘솔이 이미 1080p 높이를 거의 채우기 때문이다(결함 제어가 없는 웹캠 입력에서 콘솔 끝 1046/1080, `GuideSectionTests`). 단계가 바뀔 때 `[Guide] step i/n at Ns: 동작 · started HH:MM:SS.mmm` 한 줄을 찍는다. 글은 `Begin`에서 모두 만들고(초 글은 길이와 리드만큼) `Refresh`는 고르기만 한다. 칸은 무대를 움직이지 않고 대본을 보이기만 한다. 실행기도 같은 시작 시각으로 단계마다 시작 시각을 `Logs/demo-guide.log`에 남기고, 같은 줄과 남은 초를 터미널에도 찍는다(`GuideTimer`, #222. TTY면 한 줄을 제자리에서 고쳐 쓰고, 아니면 제어 문자 없이 줄로 찍는다). 틀린 대본(빈 단계, 0초가 아닌 첫 단계, 늘지 않는 시각, 길이가 마지막 단계보다 짧음)은 경고만 찍고 거절한다.
- **입력 칸(`SourceSection`):** 안내 띠 아래(띠가 숨어 있으면 맨 위)에 `MotionInputSelector.Inputs`의 입력마다 버튼(bvh, mvn, vmc, webcam)이 있고 지금 무대에 들어가는 입력(`CurrentInput`)을 강조한다. 누르면 Play를 멈추지 않고 입력 고르기의 `Switch`로 그 입력으로 바꾼다(#182, 이슈 #19 결정 7 "가"). 포트를 열지 못해 바꾸지 못하면 이전 입력을 그대로 두고 "포트를 열지 못해 이전 입력을 그대로 둔다"를 적는다. 입력 고르기가 없으면 버튼을 끈다. 그 아래에 소스 ID, 포트(무대가 직접 연 기본 입력이나 입력 고르기가 연 입력일 때), 상태(`Waiting` 기다리는 중, `Receiving` 받는 중, `Stalled` 멈춤, `Stopped` 닫힘)를 색으로 보인다. 기본 입력이 `Stopped`이면 "다시 열기"가 켜지고 `StageBootstrap.ReopenMotion()`을 부른다. 다시 열기는 무대가 연 기본 입력만 한다. 입력 버튼으로 고른 입력에는 "위 입력 버튼으로 고른 입력이다 · 다시 열려면 다른 입력으로 바꿨다가 돌아온다"를, 무대 밖에서 넣은 입력에는 상태만 보이고 "무대 밖에서 넣은 입력이라 여기서 다시 열 수 없다"를 적는다. `IMotionSource`, `StageBootstrap`, 같은 GameObject의 `MotionInputSelector`(입력 목록, 지금 입력, 포트)만 읽어 새 입력 어댑터가 붙어도 고칠 것이 없다(불변식 1). 바꾼 뒤 ID, 포트, 상태는 새 소스를 따른다. 포트 글은 입력마다 칸을 만들 때 미리 만들어 두어, 바꾼 뒤 그리는 틱이 할당하지 않는다(바꾸기 자체의 소켓 열기는 버튼 이벤트에서 한 번). 다만 어떤 입력을 처음 보여 주는 틱 하나는 GC.Alloc 표본을 한 번 남기고(입력마다 4개, 원인은 가르지 않았다), 둘째 틱과 다시 바꿔 온 틱부터는 없다(`MotionInputSwitchTests`, #267).
- **카메라 칸(`CameraSection`):** 구도마다 버튼 하나와 키 1, 2, 3(위 숫자, 숫자 패드)으로 `StageCameraDirector.Cut`을 부른다. 지금 나가는 구도의 버튼을 강조하고, 콘솔 밖에서 구도가 바뀌어도 따라간다. 무대가 `Ready`가 아니면 버튼이 꺼지고 눌러도 아무 일이 없다. 키는 Input System(`Keyboard.current`)으로 읽는다. 콘솔의 `Update`(기본 실행 순서)에서 자른 구도는 같은 프레임의 `StageLateUpdate`에서 카메라에 반영된다. 무대의 컷 잠금(`StageBootstrap.CutsLocked`, 위 "무대")이 켜져 있으면 버튼을 모두 끄고 키를 읽지 않으며, 설명 글이 "디렉터가 컷한다 · 디렉터가 나가면 다시 누를 수 있다"가 된다. 강조는 계속 지금 구도를 따라간다. 이 칸은 그 표시만 읽고 네트워크를 모른다(#187).
- **클린업·보정 칸(`CleanupSection`, #93):** 버튼 셋으로 `StageBootstrap.CleanMotion`(메우기), `SmoothMotion`(떨림 필터), `LockFeet`(발 고정)을 Play 중에 켜고 끈다. 켜진 버튼을 강조하고, 콘솔 밖에서 바뀌어도 따라간다. 떨림 필터는 클린업 안에 있어 클린업이 꺼지면 그 버튼이 꺼진다. 모두 섞어 넘어가 튀지 않는다(위 "클린업"의 "끄기", "리타기팅"의 발 고정). 그 아래 "대기 자세" 버튼(#183)이 `StageBootstrap.StandbyPose`(클린업의 `Standby`)를 켜고 끈다. 켜면 강조하고, 입력이 `Stalled`나 `Stopped`인데 꺼져 있으면 경고 색 테두리(`vl-button--suggest`)로 누르라고 권한다. 스스로 누르지는 않는다(이슈 #19 결정 6). `StandbyPose`는 Play 중 요청이라 장면에 저장하지 않고, 무대를 다시 만들면 새 클린업에 그대로 넣는다. 아래에 지연 평균·최대를 보인다. 같은 GameObject의 `StageOutput.Latency`에서 지연 표시와 같은 값과 글("0.0 ms")을 0.25초마다 읽는다. 할당 없이 바꾸려고 0.0\~999.9 ms 글을 처음 칸을 만들 때 한 번 만들어 둔다(넘으면 "≥ 1000 ms"). `StageOutput`이 없거나 표본이 없으면 "—"다. 키는 없다(버튼만).
- **결함 칸(`FaultSection`):** 송신기의 결함 제어 포트(기본 UDP 39601, `ControlPort`)에 `SenderFaultControl`로 말한다. 0.5초마다 상태를 묻고, 응답에 실린 상태를 끊김·가림·떨림 버튼에 보인다(켜짐 = 강조). 누르면 그 종류를 지금과 반대로 바꾸라고 보내고, 다음 응답이 버튼을 바꾼다. 결함은 송신기가 넣고 콘솔은 묻고 시킬 뿐이다. 1.5초 동안 응답이 없으면 "응답 없음"(처음 1.5초는 "기다리는 중")을 경고 색으로 보이고 버튼을 끄며, 송신기를 `--control-port`로 띄우라는 안내를 보인다. `run_demo.py`는 송신기를 이 포트(`--control-port`, 기본 39601)로 띄우고 입력 고르기의 요청 파일로 같은 포트를 콘솔에 알린다. 소켓은 블록하지 않고 송신기 포트에 connect한 UDP이고, 보내기와 받기는 `SocketError`를 돌려주는 오버로드라 송신기가 없어(ICMP 거부) 예외도 할당도 없다. 명령은 미리 바이트로 만들고 응답은 바이트에서 바로 읽는다. 소켓은 칸을 만들 때 열지만 첫 요청은 첫 `Refresh`(콘솔의 첫 Update)에 보내므로, 그 전에 `ControlPort`를 바꾸면 처음 포트에는 아무것도 가지 않는다. 소켓은 콘솔이 파괴될 때 `ConsoleSection.OnClose`에서 닫는다. `ControlPort`가 0이면 그 입력에 결함 제어가 없다는 뜻이다(웹캠 추적기, #170). 소켓을 열지 않고 아무것도 묻지 않으며, 버튼을 끄고, "응답 없음"과 송신기 안내 대신 "이 입력에는 결함 제어가 없다"를 보인다. 포트를 다시 주면 그 포트에 묻는다. 입력을 바꾸면 입력 고르기가 이 칸을 새 입력의 제어 포트로 옮긴다. 실행기가 띄우지 않은 송신기 입력은 제어할 송신기가 없어 0을 주고 "실행기가 이 입력의 송신기를 띄우지 않았다"(`NoControlHint`)를 보인다. 포트와 안내 글은 포트를 바꿀 때 만들고 `Refresh`는 그 글을 넣기만 한다.
- **입력 고르기(`MotionInputSelector`, #154):** 칸이 아니라 같은 GameObject의 컴포넌트다(이슈 #20 결정 2 "가"). 실행 순서 -1100의 `Awake`에서, 무대가 `Start`에서 Build하기 전에 고른 입력을 `StageBootstrap`에 넣는다. 고를 수 있는 입력은 `Inputs` 목록(이름, 기본 포트, 여는 함수)이고 지금은 `bvh`(39600), `mvn`(9763), `vmc`(39539), `webcam`(39700)이다. 모든 입력의 여는 함수가 이 목록에 있다. 기본 항목 `bvh`는 무대의 기본 입력으로 넘긴다: 여는 함수를 `StageBootstrap.OpenDefaultMotion`에, 포트를 `MotionPort`에 넣어 무대가 Build에서 열고 다시 열 수 있게 한다. 이 넘기기는 고른 이름과 상관없이 먼저 하고(`MotionPort`가 0이면 `bvh`의 기본 포트), 고른 입력이 `bvh`이면 포트를 그 값으로 바꾼다. 다른 입력은 이 컴포넌트가 열어 `MotionSource`에 넣고 파괴될 때 닫는다. 값은 실행기의 요청 파일(에디터에서만, 프로젝트의 `Logs/demo-input.json`, `{"input": "mvn", "port": 9763, "controlPort": 39601}`)이 있으면 그것을, 없으면 인스펙터 값(`input` 기본 `bvh`, `port` 0이면 그 입력의 기본)을 쓴다. 요청 파일에 `controlPort`가 있으면 `Start`(콘솔이 칸을 만든 뒤, 첫 요청 전)에서 결함 칸의 `ControlPort`를 그 값으로 바꿔, `run_demo.py --control-port`로 띄운 송신기에 콘솔이 묻는다. `controlPort` 0은 "이 입력에는 결함 제어가 없다"이고(`run_demo.py --input webcam`이 쓴다) 결함 칸이 그렇다고 보인다. 필드가 없으면(`RequestedControlPort` -1) 결함 칸의 기본 포트를 그대로 둔다. 모르는 이름이나 읽을 수 없는 파일은 경고만 찍고 무대 기본(`bvh`)을 둔다(불변식 5). 무대 코드는 어떤 입력 어댑터도 모른다(불변식 1). 새 입력은 `Inputs`에 한 줄과 `run_demo.py`의 `INPUTS`에 한 줄을 더한다. 웹캠은 송신기가 아니라 추적기라 `INPUTS`의 그 줄이 `tracker=True`와 가상 환경의 python을 갖는다. 실행기는 그 python으로 `Tools/webcam_tracker.py --port --camera`를 띄우고 클립, 결함 옵션, 제어 포트를 넘기지 않는다. 추적기가 0이 아닌 코드로 끝나면 추적기 로그(`Logs/demo-sender.log`)의 마지막 줄(카메라 없음, 권한 없음, 패키지 없음)을 붙여 한 줄로 찍고 끝난다.
  - **Play 중에 바꾸기(#182):** `Switch(name, port = 0)`가 목록의 여는 함수로 새 입력을 열고(`bvh`도 이때는 이 컴포넌트가 열어 가진다) `StageBootstrap.MotionSource`에 넣은 뒤 이전 입력을 닫는다. 무대가 직접 연 기본 입력은 `MotionSource`를 바꿀 때 무대가 닫는다. 클린업이 소스 인스턴스가 바뀐 것을 보고 마지막 자세에서 섞어 넘어가므로(#181) 바꾸기는 인스턴스만 바꾼다. 새 입력이 `Stopped`(포트를 열지 못함)이거나 여는 함수가 예외를 던지면 경고만 찍고 새 소스를 닫고 이전 입력을 그대로 둔다(불변식 5). 지금 입력과 같은 이름, 같은 포트면 아무것도 하지 않는다. 바꾼 뒤 결함 칸을 새 입력의 제어 포트(`ControlPortOf`)로 옮긴다. 포트는 `PortOf`(요청 파일이 적은 포트, 없으면 기본)다. 요청 파일의 `inputs`(`run_demo.py --inputs bvh,vmc`가 쓴다)는 실행기가 띄운 입력 모두를 `{"input", "port", "controlPort"}`로 적는다. 맨 위의 `input`, `port`, `controlPort`는 처음 입력이고 그대로 쓴다. 적히지 않은 입력으로 바꾸면 그 입력의 기본 포트로 열고 기다리는 중으로 보인다. 그 입력의 제어 포트는 결함 제어가 없는 입력(`MotionInput.FaultControl` false, 웹캠)이면 0, 요청 파일이 있는데 적히지 않은 송신기 입력이면 0(띄우지 않음), 요청 파일이 없으면 -1(결함 칸의 포트를 그대로 둠)이다.
  - **여러 송신기(`run_demo.py --inputs`):** 쉼표로 나눈 입력을 함께 띄운다. 입력마다 제 기본 포트로 보내 겹치지 않고(`--port`는 입력이 하나일 때만), 결함 제어 포트는 첫 송신기가 `--control-port`(기본 39601), 다음 송신기가 입력 포트와 겹치지 않는 다음 번호(39602, …)를 연다. 추적기는 0이다. 첫 송신기 말고는 로그를 `Logs/demo-sender-<입력>.log`, 결함 로그를 `Logs/demo-faults-<입력>.jsonl`에 쓴다(송신기가 결함 로그를 새로 쓰므로 나눈다). 결함 옵션은 송신기마다 같이 넘기고, 띄운 것 중 하나라도 끝나면 데모를 끝낸다.
- **칸 더하기:** 칸은 `ConsoleSection`을 상속한 클래스 하나다. `Title`, `Build(body)`(한 번, 할당해도 된다), `Refresh()`와 `HandleKeys(keyboard)`(매 프레임, 할당과 예외 없음: 값이 바뀔 때만 미리 만든 문자열로 라벨을 바꾼다)를 채우고, 연 것(소켓 등)이 있으면 `OnClose()`에서 닫고(콘솔이 파괴되거나 예외로 칸을 뺄 때 한 번), 행·버튼·설명은 `AddRow`, `AddButtonRow`, `AddButton`, `AddCaption`으로 만든다. 콘솔 어셈블리 안의 칸은 `OperatorConsole.CreateSections()`에 한 줄을 더하고, 다른 어셈블리의 칸은 `OperatorConsole.AddSection`으로 넣는다. 칸은 위에서 아래로 쌓인다. 위 클린업·보정 칸(#93)과 결함 칸(#94)이 그 예다.
- **예외와 할당:** 콘솔은 매 프레임 칸마다 `HandleKeys`, `Refresh`를 부른다. 칸이 예외를 던지면 로그를 찍고 그 칸만 빼서 콘솔과 무대는 계속 돈다(불변식 5). `OperatorConsoleTests`가 받는 중인 무대에서 한 프레임(`Tick`)이 할당하지 않는지 보고, `FaultSectionTests`가 송신기와 주고받는 틱과 송신기가 사라진 뒤의 틱이 할당하지 않는지 본다.
- **송출:** 콘솔은 안내 띠를 포함해 Syphon 화면에 없다(위 "송출"의 "보내는 그림", `GuideSectionTests.Evidence_Guide_InConsoleNotInSyphon`).

## 데이터 흐름

1. 입력 프로세스(`Tools/`)가 프레임을 UDP로 보낸다. 송신 시각 t0을 싣는다.
2. 입력 어댑터가 받아 표준 모션 프레임으로 바꾼다. 수신 시각 t1을 찍는다.
3. 한 프레임 안에서 다음 순서로 처리한다.

| 단계 | 시점(실행 순서) | 시각 |
| --- | --- | --- |
| 클린업 | `Update`(100), `HumanoidRetargeter` 안에서 리타기팅 바로 앞 | |
| 리타기팅 | `Update`(100), 클린업 다음. 컨트롤 리그에 쓴다 | t2 |
| 표정 | `Update`(200), `StageFaceExpressions`. 리타기터가 입힌 프레임의 얼굴을 VRM 표정 가중치와 시선으로 정한다(위 "표정") | |
| 실제 뼈 확정 | `LateUpdate`(11000), UniVRM `Vrm10Instance`가 컨트롤 리그를 실제 뼈로 옮기고 표정 가중치와 시선을 메시와 눈 뼈에 입힌다 | |
| 아바타별 보정(IK) | `LateUpdate`(11500), `StageLateUpdate`. 기본은 발 고정(`FootLockCorrection`) | t3 |
| 카메라 | `LateUpdate`(11500), 같은 `StageLateUpdate`에서 보정 다음(`CinemachineBrain.ManualUpdate`). 소품이 생기면 이 자리다 | |
| 송출 준비 | `LateUpdate`(12000), `StageOutput`(보낼 카메라 잇기, 지연 표시 갱신) | |
| VMC 출력(기본 꺼짐) | `LateUpdate`(12100), `VmcMotionOutput`. 이 프레임에 리타기터가 입힌 표준 프레임(`LastFrame`)을 UDP로 보낸다 | |
| 렌더, 송출 | 송출 카메라의 렌더 끝(`endCameraRendering`) | t4 |

스크립트 실행 순서는 `DefaultExecutionOrder`로 고정한다. 카메라만은 브레인의 실행 순서(패키지가 정한 100)를 쓰지 않고 `StageLateUpdate`가 직접 부른다. PlayMode 테스트(`StageOrderTests`)가 한 프레임 안에서 리타기팅 → UniVRM의 실제 뼈 쓰기 → 아바타마다 보정 → 카메라 → 렌더(t4)의 순서와 t2 < t3 < t4를 확인한다. 시각의 정의는 [measurement.md](Guides/measurement.md)에 있다.

## 표준 모션 프레임

입력 어댑터가 내보내는 유일한 형식이다. `VirtualLive.Input`의 `MotionFrame`이고, 어댑터는 `IMotionSource`를 구현한다. 형식과 경계는 [ADR-0001](Decisions/0001-motion-input-wire-format.md)을 따른다.

| 필드 | 형식 | 뜻 |
| --- | --- | --- |
| `SourceId` | 문자열 | 입력 소스 ID(`bvh-recorded` 등) |
| `Sequence` | uint32 | 송신기의 프레임 번호. 넘치면 0으로 돌아간다 |
| `SourceTime` | 초(double) | t0. 송신 기기의 시계 |
| `ReceiveTime` | 초(double) | t1. 무대 기기의 시계 |
| `HipsPosition` | `Vector3`, 미터 | 엉덩이 위치. `HipsPositionUntracked`면 뜻이 없다(위치를 아예 내지 못하는 어댑터는 유한하지 않은 값을 둔다) |
| `BoneRotations` | `Quaternion[55]` | `HumanBodyBones` 순서의 정규화 로컬 회전 |
| `BoneConfidence` | `float[55]`, 0\~1 | 관절별 신뢰도. 0이면 그 뼈는 이 프레임에 값이 없다(재는 뼈인데 가렸거나, 아래 표시로 재지 않는 뼈) |
| `UntrackedBones` | `ulong`, 뼈마다 1비트(`1 << 뼈 번호`) | 이 입력이 지금 재지 않는 뼈(ADR-0005). 그 뼈는 identity와 신뢰도 0이다. 기본 0(모두 잰다) |
| `HipsPositionUntracked` | bool | 이 입력이 지금 엉덩이 위치를 재지 않는다(ADR-0005). 기본 false |
| `IsFilled` | bool | 클린업이 끊긴 동안 메운 프레임이면 true. 마지막 자세와 시각을 되풀이한다. 어댑터는 쓰지 않는다 |
| `Face` | `FaceFrame` | 얼굴: `HasData`(얼굴이 잡힌 프레임에만 true), 블렌드셰이프 52개(0\~1, ARKit 이름 서수 순: 0 `browDownLeft` … 51 `tongueOut`; 이름·순서는 `FaceFrame.BlendShapeNames` 한 곳에만 있고, 어댑터와 무대는 `FaceFrame.Slot`으로 자리를 찾는다), 머리 회전(정규화 세계 회전), 시선(머리 공간 단위 벡터). 지금은 웹캠 어댑터만 채우고(아래 "웹캠 어댑터"), 다른 입력은 비워 둔다. 무대의 표정 단계가 읽는다(위 "표정") |

- **정규화 로컬 회전:** Unity 좌표계(왼손, Y 위, +Z 정면, 미터)에서 기준 T자세일 때 모든 뼈가 identity이고, 각 회전은 휴머노이드 부모 뼈의 정규화 좌표계 기준이다. 아바타마다 다른 뼈 축과 기준 자세는 리타기팅이 흡수한다.
- `MotionFrame`은 다시 쓰는 버퍼다. 한 번 만들고 `CopyFrom`으로 채워 프레임마다 할당하지 않는다.
- **추적하지 않음과 가림(ADR-0005):** 신뢰도 0은 "재는 뼈인데 이 프레임에 값이 없다(가림)"이고, 클린업이 마지막 자세에 붙잡는다. `UntrackedBones`의 비트는 "이 입력은 지금 이 뼈를 재지 않는다"이고, 클린업이 대기 자세의 값으로 채운다(위 "클린업"의 "추적하지 않는 뼈"). 어댑터는 어느 뼈를 재지 않는지만 표시하고(`MotionFrame.SetUntracked`), 그 뼈를 어떤 자세로 보일지는 정하지 않는다. 지금 표시를 쓰는 어댑터는 웹캠(다리, 엉덩이, 화면 밖 팔)과 VMC(정확히 identity인 다리)다. BVH·MVN 어댑터와 원격 포즈 소스는 표시를 쓰지 않는다. 클린업이 읽기 전에 버퍼의 표시를 지우므로 앞 소스의 표시가 남지 않는다. 포즈 패킷(버전 1)은 표시를 싣지 않는다.
- `IMotionSource`는 `SourceId`, `Status`(`Waiting`, `Receiving`, `Stalled`, `Stopped`), `TryReadLatest(MotionFrame)`를 가진다. 수신은 어느 스레드에서 해도 되고 읽기는 메인 스레드의 `Update`에서 한다. 새 프레임이 없으면 `false`를 돌려주고 대상 버퍼를 건드리지 않는다. 입력이 나빠졌다고 예외를 던지지 않는다(불변식 5).

## UDP 패킷

입력 프로세스 → Unity 경계의 형식이다(joint stream, 버전 1). 송신기는 자기 뼈대를 자기 좌표계 그대로 보내고, 뼈 매핑과 좌표계 변환은 Unity의 소스별 어댑터가 한다. 코덱은 C#이 `VirtualLive.Input.Wire.JointStreamCodec`, Python이 `Tools/joint_stream.py`다. 둘이 바이트 단위로 같은지는 Python이 만든 패킷 고정값(`Assets/Tests/EditMode/Fixtures/`)을 C# 테스트 `JointStreamFixtureTests`가 읽고 다시 써서 확인한다. 모든 값은 리틀 엔디언이고, 문자열은 길이 1바이트 + UTF-8이다. 기본 포트는 UDP 39600이다.

공통 머리:

| 바이트 | 형식 | 값 |
| --- | --- | --- |
| 4 | ASCII | 매직 `VLJS` |
| 1 | uint8 | 버전 `1`. 다르면 버린다 |
| 1 | uint8 | 종류: `1` 뼈대, `2` 프레임 |
| 4 | uint32 | 뼈대 ID. 송신기가 정하고 뼈대가 바뀌면 바꾼다 |
| 1 + n | 문자열 | 소스 ID, 1\~64바이트 |

뼈대 패킷(종류 1): 송신기가 시작할 때, 뼈대가 바뀔 때, 그 뒤 1초마다 보낸다. UDP가 잃을 수 있어서다.

| 바이트 | 형식 | 값 |
| --- | --- | --- |
| 2 | uint16 | 관절 수, 최대 128 |
| 관절마다 1 + n | 문자열 | 관절 이름, 최대 64바이트 |
| 관절마다 2 | int16 | 부모 관절 번호. 루트는 -1. 부모는 자식보다 앞에 온다 |
| 관절마다 12 | float32 × 3 | 부모로부터의 기준 오프셋, 송신기 단위 |

프레임 패킷(종류 2): 매 프레임 보낸다. 관절 순서는 같은 뼈대 ID의 뼈대 패킷 순서다.

| 바이트 | 형식 | 값 |
| --- | --- | --- |
| 4 | uint32 | 시퀀스 |
| 8 | uint64 | t0, 송신 기기 시계의 마이크로초 |
| 12 | float32 × 3 | 루트 위치, 송신기 단위와 좌표계 |
| 2 | uint16 | 관절 수, 최대 128 |
| 관절마다 16 | float32 × 4 | 로컬 회전 쿼터니언 (x, y, z, w), 송신기 좌표계 |
| 관절마다 1 | uint8 | 신뢰도, 0\~255를 0\~1로 |

- 길이가 맞지 않거나 머리가 틀린 패킷은 예외 없이 버린다. 남는 바이트가 있어도 버린다.
- 프레임 패킷은 MTU 하나(1400바이트) 안에 들어가게 한다. 30관절이면 약 560바이트다.

BVH 송신기(`Tools/bvh_udp_sender.py`)가 채우는 값:

- 뼈대는 BVH의 `ROOT`·`JOINT` 전부를 파일 순서대로 보낸다(`End Site`는 뺀다). 기준 오프셋은 `OFFSET` 그대로(센티미터, BVH 좌표계)다. 뼈대 ID는 뼈대 패킷 본문(관절 수부터 끝까지)의 CRC-32라서, 클립이 바뀌어 오프셋이 달라지면 ID도 바뀐다.
- 로컬 회전은 회전 채널을 파일에 적힌 순서대로 곱한 쿼터니언이다. `Zrotation Xrotation Yrotation`이면 R = Rz·Rx·Ry다.
- 루트 위치는 "몸의 이동을 싣는 관절"의 세계 위치(BVH 좌표계)다. 위치 채널 값이 클립 안에서 바뀌는 첫 관절을 고른다. 반다이남코 클립은 `joint_Root`(0번)가 원점에 고정이고 `Hips`(1번)의 위치 채널이 이동을 싣는다. 그래서 루트 위치는 Hips의 위치 채널 값과 같다.
- 클립 목록 끝에서 처음으로 돌아가거나 다음 클립으로 넘어갈 때 루트의 수평 위치(x, z)는 잇지 않는다(#205). 새 클립의 첫 프레임은 그 클립 자기 자리(위 값 그대로)에 서고, 받는 무대가 한 프레임의 엉덩이 점프를 보고 같은 Unity 프레임에 카메라를 컷해 가린다(아래 "클린업"의 "엉덩이 점프", 위 "무대"의 `StageLateUpdate`). 기본 두 클립에서 긴 클립 끝 → 짧은 클립 처음은 2.7 m, 짧은 클립 끝 → 긴 클립 처음은 0.18 m(엉덩이 점프 기준 아래라 컷 없이 한 프레임에 옮긴다), 클립 하나만 돌릴 때 짧은 클립 한 바퀴는 1.7 m, 긴 클립 한 바퀴는 0.8 m 뛴다. 아래 방향 잇기와 자세 잇기는 그대로라 몸 방향과 관절은 경계에서 튀지 않는다. 방향 잇기가 경로를 새 클립 첫 루트를 중심으로 돌리므로 첫 프레임의 루트는 옮기지 않는다. `--root-blend`(`Playlist(root_blend=True)`)는 비교용으로, "직전에 보낸 루트 − 새 클립 첫 루트"만큼의 수평 오프셋을 더하고 smoothstep으로 0까지 줄인다(가장 빠른 미끄러짐 60 cm/s, 최소 1초, 길어도 그 클립 한 바퀴). 이 방식이 보이던 모습은 [경계 컷 기록](Evidence/2026-12-17-boundary-cut/results.md)에 있다. 높이(y)는 늘 클립 값이다. 위치 채널이 움직이지 않는 클립은 원점 고정 그대로다(아래 "루트 위치(Hips)"의 원점 고정 판단).
- 같은 경계에서 몸의 수평 방향(이동 관절 Hips의 yaw)도 잇는다. "직전에 보낸 Hips 세계 회전 · 새 클립 첫 Hips 세계 회전⁻¹"을 위(Y) 축 둘레 비틀림(twist)으로 나눈 각 ψ(−180\~180°)만큼 Hips의 세계 회전 앞에 Y축 회전을 곱하고(로컬로는 P⁻¹·R(ψ)·P·L, P는 부모까지의 세계 회전), ψ를 smoothstep으로 0까지 줄인다. 세계 쪽에서 yaw만 곱하므로 이 단계만으로는 기울기(pitch, roll)가 클립 값이다(아래 자세 잇기가 경계 뒤 잠깐 섞는다). 보간 길이는 가장 빠른 각속도가 30 °/s를 넘지 않게 잡는다(최소 1초). 클립 안에서 Hips가 스스로 도는 각속도의 중앙값(17\~37 °/s)보다 느려 되돌림이 춤에 묻힌다. 한 바퀴보다 길어도 자르지 않는다. 다음 경계는 그때 보낸 방향에서 다시 재므로 차이가 쌓이지 않는다. 되돌리는 동안 루트 경로도 새 클립 첫 루트를 중심으로 같은 ψ만큼 돌려(위치 오프셋은 그 위에 더한다) 걷는 방향이 몸 방향과 맞는다. 기본 클립의 경계 yaw 차이는 15\~22°라 1초 안팎에 돌아온다. 결함 단계는 이 뒤에서 프레임을 바꾸므로 이어 붙이기에 닿지 않는다.
- 같은 경계에서 관절 회전(자세)도 잇는다. 관절마다 D = "직전에 보낸 로컬 회전 · 새 클립 첫 로컬 회전⁻¹"을 클립 로컬 회전 앞에 곱하고, D를 같은 축으로 smoothstep만큼 덜 돌려 항등까지 줄인다. 새 클립의 움직임은 첫 프레임부터 흐르고 그 위에 얹힌 차이만 줄어든다. Hips는 세계 회전에서 D = "직전 Hips 세계 회전 · 첫 Hips 세계 회전⁻¹ · R(ψ)⁻¹"(위 방향 잇기의 ψ를 뗀 기울기 성분, 위 축 성분 없음)을 R(ψ_t) 앞에 곱한다. 위 축 성분이 없는 회전이라 Hips yaw는 방향 잇기 결과와 같고, 루트 위치는 건드리지 않는다. 이동 관절의 조상(`joint_Root`)은 고정이라 섞지 않는다. 관절은 이름으로 맞추고, 이름이 없는 관절은 클립 값으로 시작한다. 보간 길이는 가장 많이 다른 관절의 되돌림 각속도가 180 °/s를 넘지 않게 잡는다(최소 0.5초, 올림, 바퀴로 자르지 않음). 기본 클립 경계의 관절 차이는 최대 110\~126°라 약 1초 걸리고, 그동안 더해지는 회전은 한 프레임에 6° 남짓이다(클립 안에서 가장 많이 움직인 관절의 한 프레임 회전은 중앙값 7\~13°). 경계 프레임은 직전 프레임과 같은 자세다.
- 나머지 관절의 위치 채널은 보내지 않는다. 반다이남코 클립에서는 `OFFSET`과 0.5 cm 안으로 같다.
- 신뢰도는 녹화 데이터라 모두 1(255)이다. 가림 결함 구간에서만 그 관절이 0이다(아래). t0은 송신 기기 벽시계(`time.time_ns()`)다.
- 시퀀스는 결함 단계 앞에서 매긴다. M2의 결함 단계(`Sender`의 `stages`. 프레임 하나를 받아 0개 이상을 돌려준다)가 프레임을 버리면 받는 쪽에서 시퀀스 빈칸으로 보인다.
- 결함 단계(`Tools/sender_faults.py`)는 기본으로 꺼져 있다. 끊김(`--fault-dropout RATE:SECONDS`)은 구간 동안 프레임을 보내지 않고, 가림(`--fault-occlusion GROUP:RATE:SECONDS`)은 구간 동안 관절 묶음의 신뢰도를 0으로 보낸다. 가린 관절의 회전 값은 그대로 실린다. 떨림(`--fault-jitter GROUP:DEGREES[:RATE:SECONDS]`)은 관절 묶음(`all`이면 모든 관절)의 로컬 회전마다 프레임마다 새로 뽑은 작은 무작위 회전을 오른쪽에 곱한다. 무작위 회전은 성분이 독립 정규 분포인 회전 벡터로, 회전각의 RMS가 DEGREES도다. 신뢰도는 그대로 1이다. RATE:SECONDS가 없으면 실행 내내 떨린다. 구간은 프레임마다 정해진 확률로 시작하고 정해진 길이만큼 이어져, 결함 프레임의 비율이 평균 RATE가 된다. 단계마다 `--seed`에서 나눈 난수열을 프레임마다 한 번 뽑아서, 같은 시드와 옵션이면 같은 시퀀스와 관절에 결함이 든다(떨림의 잡음은 구간과 다른 난수열이라 같은 시드면 같은 잡음이 나온다). 떨림, 가림, 끊김 순서로 건다. `--start N`은 시퀀스 0..N-1을 보내지 않고 결함 단계까지 돌려 버린 뒤 N부터 보내므로, 같은 시드와 옵션이면 처음부터 보낸 것과 시퀀스마다 프레임과 결함이 같다(클린업 지연 측정이 비교표와 같은 구간을 실시간으로 보낼 때 쓴다).
- 결함 구간은 끝날 때마다 JSON 한 줄로 남는다(표준 출력에 `fault ` 머리, `--fault-log` 파일). 첫 줄은 시드와 결함 설정이고, 구간 줄은 종류, 관절(떨림이면 세기 `degrees`도), 첫·마지막 시퀀스(양 끝 포함), 프레임 수, 첫·마지막 프레임을 처리한 송신 기기 벽시계(t0과 같은 시계, 마이크로초)다. 결함 비교 표([measurement.md](Guides/measurement.md) "결함 비교")가 이 로그를 쓴다.
- 결함 켜기·끄기(#94): `--control-port P`를 주면 송신기가 127.0.0.1:P(UDP)에서 제어 명령을 받는다(`Tools/sender_control.py`). 데이터그램 하나가 ASCII 명령 한 줄이다: `vlfc1 status`, `vlfc1 set KIND 0|1`(KIND는 `dropout`, `occlusion`, `jitter`). 응답은 보낸 주소로 `vlfc1 state dropout=1 occlusion=0 jitter=1 seq=N`(N은 다음에 만들 프레임의 시퀀스)이나 `vlfc1 error …` 한 줄이다. 송신기는 프레임을 만들기 직전에만 블록하지 않고 읽으므로(`Sender.control.poll`) 켜고 끄기는 늘 프레임 경계에서 일어나고 프레임 일정을 흔들지 않는다. `--start`로 건너뛰는 동안은 읽지 않는다. 제어 입력을 켜면 명령줄에서 주지 않은 종류도 기본 세기(끊김 `0.05:1.0`, 가림 `left-arm:0.15:1.5`, 떨림 `all:3:0.3:2.0`, 결함 비교와 같다)로 만들어 꺼 둔 채 시작하고, 명령줄에서 준 종류는 그 세기로 켜 둔다. 꺼진 단계도 난수를 켜졌을 때와 똑같이 뽑고 결과만 싣지 않는다. 그래서 결함 위치는 켜고 끈 이력과 상관없이 프레임 순번으로 정해지고, 같은 시드에서 같은 시퀀스에 켜고 끄면 출력이 바이트까지 같다. 끈 동안의 프레임은 그 결함이 없는 출력, 켠 동안은 늘 켠 출력과 같다(`test_sender_control.py`). 결함 로그의 설정 줄에 `control`(포트와 시작 상태)이 붙고, 바꿀 때마다 `{"type": "control", "kind", "enabled", "sequence", "micros"}` 줄이 남는다. `--control-port`가 없으면 결함 단계와 출력은 이전과 같다.

웹캠 추적기(`Tools/webcam_tracker.py`, #166)는 joint stream이 아니라 자기 형식(webcam stream, 버전 2)을 보낸다. MediaPipe Tasks의 Face Landmarker와 Pose Landmarker가 낸 값을 그대로 담고, 점 → 뼈 매핑과 좌표계 변환은 웹캠 어댑터(아래 "웹캠 어댑터")가 한다(ADR-0001 결정 1). 코덱은 Python이 `Tools/webcam_stream.py`다. 리틀 엔디언, 문자열은 길이 1바이트 + UTF-8, 기본 포트는 UDP 39700(`WebcamUdpMotionSource.DefaultPort`)이다. 프레임마다 패킷 하나이고 머리가 없다(뼈대 패킷 같은 것이 없다).

| 바이트 | 형식 | 값 |
| --- | --- | --- |
| 4 | ASCII | 매직 `VLWC` |
| 1 | uint8 | 버전 `2`(#233에서 이미지 좌표를 더함). 다르면 버린다 |
| 1 | uint8 | 표시: `0x01` 몸 있음, `0x02` 얼굴 있음, `0x04` 이미지 좌표 있음(몸이 있을 때만). 다른 비트가 켜져 있거나 몸 없이 이미지 좌표가 켜져 있으면 버린다 |
| 1 + n | 문자열 | 소스 ID, 1\~64바이트(기본 `webcam`) |
| 4 | uint32 | 시퀀스. 추적기가 읽은 카메라 프레임마다 1씩 는다 |
| 8 | uint64 | t0, 카메라 프레임 읽기가 끝난 때의 송신 기기 벽시계 마이크로초 |
| 1 | uint8 | 몸 점 수. 몸이 있으면 33, 없으면 0 |
| 점마다 20 | float32 × 5 | 세계 좌표 x, y, z(미터, 두 엉덩이 가운데 원점, x 화면 오른쪽, y 아래, z 화면 안쪽), visibility, presence(0\~1). MediaPipe 그대로 |
| 이미지 좌표가 있으면 4 | float32 | 카메라 영상의 가로 / 세로 |
| 이미지 좌표가 있으면 점마다 8 | float32 × 2 | 같은 점의 이미지 좌표 x, y(영상의 가로와 세로를 각각 0\~1로, x 오른쪽, y 아래). MediaPipe 그대로 |
| 1 | uint8 | 블렌드셰이프 수. 얼굴이 있으면 52, 없으면 0 |
| 얼굴이 있으면 208 | float32 × 52 | 블렌드셰이프 값(0\~1), 아래 고정 순서 |
| 얼굴이 있으면 64 | float32 × 16 | 얼굴 변환 행렬 4×4, 행 우선(m00, m01, …, m33). MediaPipe 그대로 |

- 몸 점 순서는 MediaPipe `PoseLandmark` 순서다: 0 `nose`, 1\~6 눈(`left_eye_inner`, `left_eye`, `left_eye_outer`, 오른쪽 셋), 7·8 귀, 9·10 입, 11·12 어깨, 13·14 팔꿈치, 15·16 손목, 17·18 새끼, 19·20 검지, 21·22 엄지, 23·24 엉덩이, 25·26 무릎, 27·28 발목, 29·30 뒤꿈치, 31·32 발끝(짝마다 앞 번호가 `left`). 목록은 `webcam_stream.LANDMARK_NAMES`에 있다.
- 블렌드셰이프 순서는 Face Landmarker 블렌드셰이프 모델의 출력 순서(MediaPipe 1.4.0 `Blendshapes`)다: `_neutral`, 그다음 ARKit 이름 51개를 알파벳 순으로(`browDownLeft` … `noseSneerRight`). `tongueOut`은 없다. 목록은 `webcam_stream.BLENDSHAPE_NAMES`에 있다. 패킷에 이름표를 싣지 않는 것은 이름 52개가 약 700바이트라 MTU 하나를 넘기 때문이다. 추적기는 모델이 낸 이름으로 자리를 찾아 쓰므로(목록에 없는 이름은 버리고 내지 않은 이름은 0) 모델 출력 순서가 바뀌어도 패킷 순서는 같다. 순서를 바꾸려면 버전을 올린다.
- 왼쪽·오른쪽은 화면 속 사람 기준이다(MediaPipe 그대로, 영상을 뒤집지 않는다). 사람이 카메라를 보고 서면 그 사람의 `left_*` 점이 화면 오른쪽(x > 0)이다.
- 사람이 없거나 얼굴이 없는 프레임도 보낸다. 없는 쪽은 표시 비트가 꺼지고 개수가 0이며 값이 없다. 추적기는 몸이 있으면 이미지 좌표 블록(268바이트)을 늘 싣는다. 몸, 이미지 좌표, 얼굴이 모두 있으면 1227바이트(소스 ID `webcam`), 소스 ID 64바이트여도 1285바이트(`WebcamPacket.MaxPacketSize`)라 MTU 하나(1400바이트) 안이다.
- 표시와 개수가 맞지 않거나, 길이가 맞지 않거나(남는 바이트 포함), 머리가 틀린 패킷은 버린다. 좌표가 유한하지 않거나 visibility·presence가 비어 있을 수 있다: 추적기는 비어 있는 visibility·presence만 0으로 쓰고 나머지는 거르지 않는다(어댑터가 거른다). 점 좌표가 비어 있으면 NaN이다.
- 추론은 CPU 위임, VIDEO 모드(프레임마다 동기 호출)다. 사람과 얼굴은 하나씩만 잡는다(`num_poses`, `num_faces` 1). 모델은 Face Landmarker(`face_landmarker.task`)와 Pose Landmarker full(`pose_landmarker_full.task`)이고 `Tools/fetch_webcam_models.py`로 받는다([Assets.md](Assets.md) "웹캠 추적기 모델").
- 웹캠은 실제 입력이라 결함 단계와 `--control-port`가 없다. 표준 출력에 1초마다 `frames N  face F%  body B%  arms in L l% R r%  capture->send avg A ms max M ms`를 찍는다. `arms in`은 몸을 잡은 프레임 중 사람 자신의 왼팔·오른팔이 화면 안이었던 비율이다(팔꿈치·손목 presence가 모두 0.5 이상, 어댑터의 "화면 밖 팔"과 같은 기준, #218). 캡처→보냄은 카메라 읽기가 끝난 때부터 `sendto`가 돌아온 때까지다(색 변환과 두 추론 포함). 카메라, 모델, 패키지가 없으면 이유를 한 줄 찍고 종료 코드 2로 끝난다.
- 의존 패키지(MediaPipe, OpenCV)는 추적기 전용 가상 환경(`Tools/webcam/.venv`, `Tools/webcam/requirements.txt`)에 둔다(이슈 #21 결정 5 "가"). 추적기 파일은 그 둘을 실행할 때만 불러오므로 `python3 -m unittest discover -s Tools`가 그 둘 없이 돈다. `run_demo.py --input webcam`은 이 가상 환경의 python(`Tools/webcam/.venv/bin/python`)으로 추적기를 띄우고, 가상 환경이나 모델이 없으면 만드는 명령을 알려 주고 아무것도 띄우지 않는다.
- 어댑터 확인용 합성 고정값(T자세, 왼팔 들기, 얼굴 없음, 사람 없음)과 그것을 만드는 스크립트가 `Assets/Tests/EditMode/Fixtures/`의 `webcam_*.bytes`, `make_webcam_fixture.py`다. 사람 얼굴이나 녹화에서 나온 값이 아니다.

## UDP 수신 공통

UDP로 받는 어댑터는 `VirtualLive.Input.Udp`의 `UdpFrameReceiver<TFrame>`(`Udp/UdpFrameReceiver.cs`) 위에 패킷 해석만 더한다. 이 타입은 패킷 형식을 모른다(#59). 새 UDP 어댑터는 이 파일을 고치지 않고 처리기와 변환만 쓴다. UDP 어댑터는 `IMotionSource` 대신 그것을 잇는 `IUdpMotionSource`(`Input/IUdpMotionSource.cs`, 받는 포트 `Port`. 묶은 포트이고 `Dispose` 뒤에도 그대로다. 0은 처음에 포트를 열지 못했을 때뿐이다)를 구현해, 어댑터 밖의 코드(VMC 출력의 자기에게 보내기 검사)가 어댑터 타입 없이 포트를 묻게 한다(#281). 포트로 받지 않는 입력은 구현하지 않는다.

- 백그라운드 스레드가 UDP(기본 루프백)를 받고 패킷마다 t1을 찍은 뒤 어댑터의 처리기(`UdpPacketHandler<TFrame>`)를 부른다. 처리기는 수신 스레드에서 패킷을 뒤 버퍼에 해석하고 결과를 돌려준다: `Ignored`(버린다), `Frame`(최신 프레임이 되지만 아직 쓸 수 없다. 예: 뼈대를 모르는 프레임), `UsableFrame`(최신 프레임이 되고 받은 것으로 센다).
- 최신 프레임 교환: 버퍼 셋(뒤, 최신, 앞)을 잠금 안에서 바꾸기만 하고 복사하지 않는다. 메인 스레드의 `TryTakeLatest`가 지난번 뒤로 온 가장 새 프레임과 그 t1을 내준다. 사이에 여러 프레임이 오면 가장 새 것만 남는다.
- 끊김 판정(`Status`): `UsableFrame`이 아직 없으면 `Waiting`, 마지막 `UsableFrame` 뒤 `StallTimeout`이 지나면 `Stalled`, 포트를 열지 못했거나(이미 쓰는 포트, 0\~65535 밖의 번호) `Dispose`했으면 `Stopped`다. 포트 문제는 경고만 찍고 예외를 던지지 않는다. 처리기가 예외를 던지면 그 패킷만 버리고 스레드는 계속 돈다(불변식 5).
- t1 시계는 `Stopwatch`(단조, 스레드 안전)의 초다(`VirtualLive.Input.MotionClock.Seconds`, BVH 어댑터의 `ClockSeconds`도 같은 값). t2\~t4도 같은 시계로 찍어야 t1에서 뺄 수 있다.

## BVH 어댑터

`VirtualLive.Input.Bvh`의 파일 하나(`Bvh/BvhUdpMotionSource.cs`)가 BVH 송신기의 패킷을 표준 모션 프레임으로 바꾼다. BVH 뼈대에 관한 지식은 이 파일 밖으로 나가지 않는다(불변식 2).

- `BvhUdpMotionSource`(`IUdpMotionSource`): 위 공통 수신기를 하나 들고(기본 포트 39600, 끊김 0.25초) joint stream 패킷 처리기만 더한다. 뼈대 패킷은 수신 스레드에서 뼈대 ID가 바뀔 때만 해석해 넘기고, 프레임 패킷은 뼈대를 아는 프레임만 `UsableFrame`으로 낸다. 변환은 메인 스레드의 `TryReadLatest`에서 한다. 소스 ID가 다른 패킷, 아직 받지 못한 뼈대 ID의 프레임, 깨진 패킷은 버린다.
- 상태는 공통 수신기의 판정 그대로다. 쓸 수 있는 프레임은 뼈대를 아는 프레임이다. 0.25초는 30 fps에서 약 7프레임이다. 건강한 로컬 송신기의 흔들림보다 길고(송신기도 0.25초 밀리면 일정을 다시 잡는다), 운영자가 끊김을 바로 볼 만큼 짧다. 한두 프레임 빠지는 것은 끊김이 아니고, 부르는 쪽이 자세를 유지한다.
- `BvhJointStreamConverter`: 매핑표(`BoneMap`), 좌표계 변환, 정규화를 한다. EditMode에서 따로 테스트한다.

**매핑표:** 클립의 관절 21개를 같은 이름의 `HumanBodyBones`에 잇는다(`Hips`, `Spine`, `Chest`, `Neck`, `Head`, `Shoulder_L` → `LeftShoulder`, `UpperArm_L` → `LeftUpperArm`, `LowerArm_L` → `LeftLowerArm`, `Hand_L` → `LeftHand`, `UpperLeg_L` → `LeftUpperLeg`, `LowerLeg_L` → `LeftLowerLeg`, `Foot_L` → `LeftFoot`, `Toes_L` → `LeftToes`, 오른쪽도 같다). 원점에 고정된 `joint_Root`는 잇지 않는다. 클립에 없는 뼈(`UpperChest`, 손가락, 눈, 턱)는 identity와 신뢰도 0이다.

**좌표계:** BVH는 오른손, Y 위, 센티미터이고 연기자가 +Z를 보며 왼쪽이 +X다. Unity는 왼손, 미터이고 +Z를 볼 때 왼쪽이 -X다. X를 뒤집으면 연기자가 그대로 +Z를 보고 왼손도 왼쪽에 남는다. 위치는 (-x, y, z) / 100, 회전 (x, y, z, w)는 (x, -y, -z, w)가 된다.

**정규화:** 이 클립의 관절 축은 뼈가 로컬 X를 따라가는 방식이고(왼쪽과 몸통은 +X, 오른쪽은 -X), 회전이 0인 기준 자세는 T자세가 아니다. 그래서 매핑표의 행마다 T자세에서 그 관절의 로컬 X, Y축이 향하는 세계 방향을 적었다. 서 있는 프레임에서 축을 읽었다. 짧은 클립에서는 무릎이 정규화 X축으로, 팔꿈치가 Y축으로만 굽는다(축 밖 회전 0.3° 이하, 5프레임마다 잰 값). 긴 클립은 원본 로컬 회전에 이미 아래팔 비틀림과 축 밖 회전이 섞여 있다(팔꿈치 중앙값 약 15°). 주된 굽힘 축은 같아서 매핑표는 두 클립에 같이 쓴다. 발은 발바닥이 바닥에 닿을 때의 기울기인 앞쪽 아래 40°로 둔다(두 클립의 접지 프레임 중앙값이 40.5°, 40.9°). 정규화 세계 회전은 `세계 회전 × T자세 회전⁻¹`이다. 각 뼈의 정규화 로컬 회전은 가장 가까운 매핑된 조상의 정규화 세계 회전에 대한 상대값이다.

**루트 위치(Hips):** 프레임의 루트 위치는 송신기가 고른 "몸의 이동을 싣는 관절"의 세계 위치이고, 패킷에는 어느 관절인지가 없다. 어댑터는 이것을 Hips 위치로 쓴다(이 클립들에서는 Hips가 그 관절이다). 위치 채널이 하나도 움직이지 않는 클립에서는 송신기가 0번 관절(`joint_Root`, 원점 고정)을 고르고, 그대로 쓰면 골반이 바닥에 붙는다. 그래서 루트 위치가 0번 관절의 기준 오프셋에서 1 cm 안이고 Hips가 0번 관절이 아니면, 그 값을 0번 관절의 위치로 읽고 이 프레임의 회전과 기준 오프셋으로 Hips까지 내려가 위치를 구한다. 이 클립의 뼈대에서는 Hips가 기준 높이(약 0.91 m)에 놓인다. 움직이는 클립에서 Hips가 원점의 바닥 높이를 지나는 일은 없다고 본다.

**나쁜 값:** NaN, 무한대, 크기가 거의 0인 쿼터니언은 그 관절의 마지막 정상 로컬 회전으로 바꾸고, 그 뼈의 신뢰도를 이 프레임에서 0으로 둔다. 자식 뼈는 바꾼 값으로 계산해 그대로 신뢰도를 가진다. 유한하지 않은 루트 위치는 마지막 Hips 위치를 유지한다. 어떤 경우에도 예외를 던지지 않는다(불변식 5).

## MVN 어댑터

`VirtualLive.Input.Mvn`의 파일 하나(`Mvn/MvnUdpMotionSource.cs`)가 MVN 실시간 스트림 자세 메시지 02를 표준 모션 프레임으로 바꾼다(#153). 공통 UDP 코드, 표준 프레임, BVH 어댑터, 클린업, 리타기팅, 무대는 이 어댑터를 모른다(불변식 1). MVN 분절에 관한 지식은 이 파일 밖으로 나가지 않는다(불변식 2).

- `MvnUdpMotionSource`(`IUdpMotionSource`): 공통 수신기를 하나 들고(기본 포트 9763, 소스 ID `mvn-recorded`, 끊김 0.25초) 데이터그램 처리기만 더한다. MVN 형식에는 뼈대 패킷이 없어서 읽힌 데이터그램은 모두 `UsableFrame`이다. 변환은 메인 스레드의 `TryReadLatest`에서 한다.
- `MvnDatagram.TryRead`(수신 스레드): `MXTP02`, 데이터그램 번호 0x80(한 데이터그램에 다 든 표본), 정한 캐릭터 ID(기본 0)만 받는다. 다른 메시지 종류, 나뉜 표본, 페이로드 크기가 길이 − 24나 항목 수 × 32와 다른 데이터그램, 몸 분절 1\~23 밖의 분절 ID가 하나라도 있는 데이터그램은 통째로 버린다. 소품과 손가락 항목(ID 24 이상)이 붙는 흐름도 그래서 버린다. 실제 장비에서 소품이나 손가락을 켜고 보내면 모든 데이터그램이 버려져 소스가 `Waiting`에 머문다(이 송신기는 몸 분절만 보낸다). 항목 수가 23보다 적으면(가림) 실린 분절만 표시한다. 할당이 없다.
- `MvnFrameConverter`(메인 스레드): 매핑표(`SegmentMap`), 좌표계 변환, 정규화, 나쁜 값 처리를 한다. EditMode에서 따로 테스트한다.

**매핑표:** 분절 번호 순서(분절 ID − 1)로 MVN 몸 계층과 함께 적었다. Pelvis → `Hips`, L3 → `Spine`, T8 → `Chest`, Neck, Head, Right/LeftShoulder → `Right/LeftShoulder`, UpperArm → `UpperArm`, ForeArm → `LowerArm`, Hand → `Hand`, UpperLeg → `UpperLeg`, LowerLeg → `LowerLeg`, Foot → `Foot`, Toe → `Toes`. L3와 T8은 BVH 클립의 Spine, Chest 관절과 같은 몸 부위다(송신기 표를 거꾸로 본 것). L5와 T12는 잇지 않는다. 방향이 전역 값이라 따로 할 일이 없고, `Spine`은 Pelvis 기준, `Chest`는 L3 기준으로 계산해 두 분절의 회전이 흡수된다. 분절이 없는 뼈(`UpperChest`, 손가락, 눈, 턱)는 identity와 신뢰도 0이다.

**좌표계:** MVN은 오른손, Z 위, 센티미터다. 명세에 identity 자세의 정면이 없어서 송신기와 같이 정면 +X, 왼쪽 +Y로 가정한다. Unity는 왼손, Y 위, 미터이고 정면 +Z, 왼쪽 -X다. 위치 (x, y, z)는 (-y, z, x) / 100이 된다. 축 바꿈이 반사(행렬식 -1)라서 방향 (re, i, j, k)는 Unity (x, y, z, w) = (j, -k, -i, re)가 된다.

**정규화:** MVN 방향은 전역 값이고 T자세에서 모든 분절이 identity라서, 축만 바꾸면 그대로 정규화 세계 회전이다. 각 뼈의 정규화 로컬 회전은 가장 가까운 이은 조상 분절의 정규화 세계 회전에 대한 상대값이다. 신뢰도는 형식에 칸이 없어서 실린 분절은 1이다. 같은 녹화 프레임을 BVH 어댑터와 이 어댑터로 바꾸면 두 쪽 모두 가진 뼈 21개가 0.1° 안에서 같고 Hips 위치가 0.1 mm 안에서 같다(교차 고정값, `MvnFrameConverterTests`).

**헤더:** 시퀀스는 표본 번호, t0(`SourceTime`)은 데이터그램 시각(ms)을 초로 바꾼 값이다. 이 시각은 녹화 시작(송신기는 첫 프레임)부터 지난 시간이라 벽시계가 아니다. 클린업은 t0의 차이만 쓴다. 그래서 이 소스에서는 t1 − t0(송신에서 수신까지의 지연)이 뜻을 갖지 않는다. 화면의 지연 표시(t1 → t4)는 t0을 쓰지 않아 영향이 없다.

**나쁜 값:** 데이터그램에 없는 분절(가림)과 NaN, 무한대, 크기가 거의 0인 쿼터니언은 그 뼈의 마지막 정상 로컬 회전과 신뢰도 0이다. 정상 값이 아직 없었으면 identity다. 그 분절의 세계 회전은 부모 세계 회전 × 지킨 로컬 회전으로 다시 세워, 자식 뼈는 그 기준으로 계산해 그대로 신뢰도를 가진다. Pelvis가 없거나(Hips가 가려지면 송신기는 Pelvis와 L5를 뺀다) 위치가 유한하지 않으면 마지막 Hips 위치를 유지한다. 어떤 경우에도 예외를 던지지 않는다(불변식 5).

## VMC 어댑터

`VirtualLive.Input.Vmc`의 두 파일이 VMC 프로토콜(OSC 1.0 over UDP)의 자세 메시지를 표준 모션 프레임으로 바꾼다(#158). `Vmc/VmcOsc.cs`는 OSC 읽기·쓰기이고(이슈 #37 결정 1 "가", 라이브러리를 쓰지 않는다), `Vmc/VmcUdpMotionSource.cs`가 어댑터다. 공통 UDP 코드, 표준 프레임, BVH·MVN 어댑터, 클린업, 리타기팅, 무대는 이 어댑터를 모른다(불변식 1). VMC 주소와 뼈 이름에 관한 지식은 이 두 파일 밖으로 나가지 않는다(불변식 2).

- `VmcUdpMotionSource`(`IUdpMotionSource`): 공통 수신기를 하나 들고(기본 포트 39539, 소스 ID `vmc`, 끊김 0.25초) 데이터그램 처리기만 더한다. 받는 주소는 기본 루프백이고 생성자의 `address`로 바꾼다(다른 기기의 도구에서 받으려면 `IPAddress.Any`). 같은 맥의 외부 도구에서 받을 때는 `run_demo.py --input vmc --external`이 녹화 송신기 없이 무대를 띄운다(#161, 순서는 [vmc-tool-check.md](Guides/vmc-tool-check.md)). 변환은 메인 스레드의 `TryReadLatest`에서 하고, t0은 `VmcPoseClock`이 정한다(아래 "자세 묶기와 t0").
- `VmcOsc`(수신 스레드): 메시지와 번들(중첩 포함, 깊이 8까지)을 할당 없이 푼다. 주소(`/`로 시작)와 형식 태그(`,`로 시작) 문자열의 NUL 끝과 4바이트 패딩, 알려진 형식 태그(`i f s S b h t d T F N I`), 인자 길이가 메시지 길이와 꼭 맞는지를 본다. 틀린 메시지는 그것만 버린다. 번들 원소 크기가 0 이하, 4의 배수가 아님, 번들 밖으로 나감이면 그 번들의 나머지를 버린다(앞 원소는 이미 쓴다). 깊이 8을 넘는 번들은 버린다. `OscWriter`는 고정 버퍼에 메시지와 번들을 쓴다(테스트, 위 "송출"의 "VMC 출력").
- `VmcPoseState`(수신 스레드): 데이터그램 사이에 자세를 쌓아 두고, 쓸 수 있는 메시지가 하나라도 든 데이터그램이 끝날 때마다 그 상태를 프레임 버퍼(`VmcFrame`)에 복사해 `UsableFrame`으로 낸다. 쓸 수 있는 메시지가 없는 데이터그램(`/VMC/Ext/OK`, `/VMC/Ext/T`만 있거나 깨진 것)은 `Ignored`다. 데이터그램마다 자세 번호(`VmcFrame.Pose`)도 정한다(아래 "자세 묶기와 t0").
- `VmcFrameConverter`(메인 스레드): 표준 프레임을 채운다. EditMode에서 따로 테스트한다.

**읽는 메시지:** `/VMC/Ext/Root/Pos`(이름, 위치 3, 회전 x y z w. 이름 뒤 값 7개 또는 13개이고 8번째부터인 MR 스케일·오프셋은 쓰지 않는다)와 `/VMC/Ext/Bone/Pos`(뼈 이름, 로컬 위치 3, 로컬 회전 x y z w)만 쓴다. 남는 인자는 무시하고, 다른 주소, 인자가 모자라거나 형식이 `s` + `f` 7개가 아닌 메시지는 버린다. `/VMC/Ext/T`(송신 시각, `f` 하나)는 시계로 쓰지 않고 데이터그램을 자세로 묶는 표시로만 읽는다(아래). 표정(`/VMC/Ext/Blend/Val`, `Blend/Apply`)은 읽지 않아 이 입력의 얼굴 칸은 늘 비어 있다(이슈 #37에서 범위 밖으로 정함).

**뼈 이름:** VMC 뼈 이름은 `HumanBodyBones`의 이름이다. 미리 만든 표(이름 → 번호, 55개, 대소문자 구분)로 잇고, 모르는 이름은 버린다.

**좌표계·기준 자세 가정(이슈 #37 결정 2 "가"):** 값은 송신 모델 `Transform`의 Unity 로컬 값이다. 송신 모델의 원본 뼈가 T자세에서 모두 identity이고 각 뼈의 Transform 부모가 휴머노이드 부모라고 가정해, `Bone/Pos` 회전을 그대로 정규화 로컬 회전으로 쓴다. 송신 모델의 뼈 축이 T자세에서 identity가 아니면(일반 VRM·FBX 모델을 그대로 보내는 도구) 회전이 그 기준 자세만큼 틀어진다. 이 가정을 풀려면 송신 모델의 기준 자세를 알아야 하는데 VMC에는 그 칸이 없다. Hips의 회전은 `Root/Pos 회전 × Hips 회전`, 위치는 `Root/Pos 위치 + Root/Pos 회전 × Hips 위치`(미터)다. `Root/Pos`가 아직 없으면 원점, identity다. Hips 밖 뼈의 위치는 쓰지 않는다. 같은 녹화 프레임을 BVH 어댑터와 이 어댑터로 바꾸면(번들 2개를 차례로 넣은 뒤) 두 쪽 모두 가진 뼈 21개가 0.1° 안에서 같고 Hips 위치가 0.1 mm 안에서 같다(교차 고정값, `VmcPoseStateTests`).

**프레임 경계(이슈 #37 결정 3 "가"):** VMC에는 프레임 번호도 프레임 끝 표시도 없고, 한 자세가 번들 여러 개(데이터그램 여러 개)로 나뉜다. 그래서 데이터그램이 끝날 때마다 프레임을 낸다. 받은 지 0.1초(`FreshWindow`, 생성자에서 바꿀 수 있다) 안인 뼈만 신뢰도 1이고, 그보다 오래된 뼈는 마지막 회전과 신뢰도 0이다. 한 번도 받지 않은 뼈는 identity와 신뢰도 0이다. 그래서 한 자세가 두 번들로 오면 첫 번들 뒤의 프레임은 둘째 번들 뼈들이 앞 자세(또는 신뢰도 0)이고, 둘째 번들 뒤에 자세가 맞춰진다. 송신 간격이 0.1초보다 길면 다음 데이터그램에 없는 뼈가 신뢰도 0으로 보인다.

**자세 묶기와 t0(#176):** 데이터그램이 끝날 때 `VmcPoseState`가 그것이 지금 자세에 속하는지 정한다. 먼저 `/VMC/Ext/T` 값이 지금 자세의 값과 꼭 같고 그 자세의 첫 데이터그램에서 `FreshWindow`(0.1초) 안이면 같은 자세다. 아니면(T가 없거나 다르면) 앞 데이터그램과 `PoseWindow`(2 ms) 안에 왔을 때 같은 자세다. 둘 다 아니면 새 자세이고 번호가 1 는다. 쓸 수 없는 데이터그램(T만 든 것 등)도 묶기에는 센다. 메인 스레드의 `VmcPoseClock`은 자세 번호가 바뀐 뒤 처음 읽은 프레임의 수신 시각을 t0으로 기억하고, 같은 자세의 다음 읽기에도 같은 t0을 준다.
- **2 ms의 근거:** 송신기는 한 자세의 번들을 연달아 보내 루프백에서 번들 사이 간격은 수십 µs이고, 자세 사이는 120 fps 송신에서도 8 ms 넘게 떨어진다. 2 ms는 한 자세의 번들 사이 간격보다 넉넉하고 자세 사이 간격보다 네 배 작다(잰 간격은 [VMC 자세 묶기 기록](Evidence/2026-12-17-vmc-demo/pose-grouping.md)). 창은 앞 데이터그램부터 재므로 번들 4개(뼈 55개)도 이어 묶인다. 우리 송신기는 T를 첫 번들에만 실어서 둘째 번들은 이 창으로 묶인다.
- **T를 먼저 보는 이유와 상한:** 번들 사이를 더 띄워 보내는 VMC 앱도 T가 같으면 한 자세로 묶인다. T가 멈춘 송신기가 t0 하나를 계속 쓰지 않도록 같은 T는 0.1초까지만 묶는다. 그 뒤의 뼈는 어차피 신뢰도 0이 된다(위 "프레임 경계").
- **클린업이 받는 것:** 같은 자세를 두 번 읽으면 t0 차이가 꼭 0이다. `MotionCleanup.FilterStep`은 t0 차이가 0보다 클 때만 그 값을 쓰고, 아니면 읽기 시계(앞 읽기와의 간격, 보통 렌더 한 프레임)를 쓴다. 그래서 새 경로 없이 떨림 필터가 그 읽기에서 보통 크기의 간격으로 움직인다. 어댑터는 프레임을 기다리거나 늦추지 않으므로 지연은 늘지 않는다.
- **t1 − t0:** t0은 그 자세에서 처음 읽은 프레임의 t1이라 0 이상이고, 같은 자세의 다음 읽기에서는 번들 사이 간격(수십 µs)만큼이다.

**묶는 이유:** 묶지 않으면 렌더가 두 번들 사이에서 읽을 때 다음 읽기의 t0 간격이 수십 µs라 떨림 필터가 거의 움직이지 않아 무대가 한 렌더 프레임 멈춘다. 묶으면 같은 자세를 다시 읽어도 t0 간격이 0이라 위 규칙대로 읽기 시계를 쓴다. 전후 측정은 [VMC 자세 묶기 기록](Evidence/2026-12-17-vmc-demo/pose-grouping.md)에 있다.

**신뢰도·시퀀스의 한계:** VMC에는 신뢰도 칸이 없다. 가림은 송신 쪽이 그 뼈를 빼는 것으로만 보이고, 위 창이 지나야 신뢰도 0이 된다(최대 0.1초 늦다). 렌더가 두 번들 사이에서 읽으면 그 프레임은 손·발가락이 한 송신 프레임 앞 자세다. 시퀀스는 어댑터가 쓸 수 있는 데이터그램마다 1씩 매기는 번호라 손실과 순서 뒤바뀜을 재지 못한다(빈칸이 생기지 않는다).

**나쁜 값:** NaN, 무한대, 크기가 거의 0인 쿼터니언은 그 뼈의 마지막 정상 회전을 지키고 그 뼈를 받지 않은 것으로 돌려 신뢰도 0이다. 다음 정상 값이 오면 돌아온다. 크기가 1이 아닌 쿼터니언은 정규화한다. 유한하지 않은 Hips 위치와 `Root/Pos` 위치, 나쁜 `Root/Pos` 회전은 마지막 값을 지킨다. 깨진 OSC 입력은 위 규칙대로 버린다. 어떤 경우에도 예외와 프레임마다의 할당이 없다(불변식 5).

**다리를 추적하지 않는 도구(#238, ADR-0005):** 위 "좌표계·기준 자세 가정"은 Hips 위치를 "선 자세일 때의 실제 엉덩이 높이"로 읽는다. 이슈 #161에서 받은 도구는 다리를 추적하지 않아 다리 회전을 모두 정확히 identity로 보내고, Hips 위치를 (0.011, 0.508, 2.1) m처럼 다른 기준으로 보냈다. 그대로 쓰면 리타기터가 엉덩이를 0.4 m쯤 낮게 두어 무릎이 굽고 무대 뒤로 2.1 m 밀린다. 그래서 `VmcFrameConverter`는 허벅지·정강이 넷(`JudgedLegBones`)이 모두 받은 지 0.1초 안이고 회전이 정확히 identity(x, y, z가 0, w 부호는 상관없음)인 프레임에서 다리 뼈 여덟(`LegBones`, 발과 발가락 포함)과 엉덩이 위치를 "추적하지 않음"으로 표시한다. 표시된 다리는 identity와 신뢰도 0이고, 엉덩이 위치는 보낸 값을 그대로 둔다(쓰지 않는다). 클린업이 다리를 선 자세, 엉덩이를 원점 (0, 0.92, 0)에 둔다(위 "클린업"의 "추적하지 않는 뼈"). 도구의 앞뒤 2.1 m와 좌우 흔들림은 버린다. 잰 다리는 float 값이 정확히 identity로 오지 않으므로, 다리 하나라도 identity가 아닌 첫 프레임부터 다시 추적함이다. 녹화 송신기(`vmc_udp_sender.py`)와 무대의 VMC 출력을 다시 받는 경우(`VmcMotionOutputTests`)는 다리가 identity가 아니라 그대로다. 한계: 이 판정은 #161의 도구 하나의 관찰에 기댄다. 다리를 추적하면서 Hips 위치를 다른 기준으로 보내는 도구는 여전히 틀린 높이로 들어온다. 웹캠 입력이던 무대의 VMC 출력(선 다리, identity)을 받으면 받는 쪽은 그 다리를 추적하지 않음으로 읽는데, 보낸 쪽에서도 재지 않은 다리라 뜻이 맞다. `VmcUntrackedLegsTests`(EditMode)와 `VmcToolStageTests`(PlayMode, 두 무대 아바타가 무릎을 펴고 제자리 0.1 m 안에 선다)가 본다.

## 웹캠 어댑터

`VirtualLive.Input.Webcam`의 파일 하나(`Webcam/WebcamUdpMotionSource.cs`)가 웹캠 추적기의 webcam stream 패킷(위 "UDP 패킷")을 표준 모션 프레임으로 바꾼다(#168). 공통 UDP 코드, 표준 프레임, 다른 어댑터, 클린업, 리타기팅, 무대는 이 어댑터를 모른다(불변식 1). MediaPipe 점 번호, 블렌드셰이프 이름 순서, 카메라 축에 관한 지식은 이 파일 밖으로 나가지 않는다(불변식 2).

- `WebcamUdpMotionSource`(`IUdpMotionSource`): 공통 수신기를 하나 들고(기본 포트 39700, 소스 ID `webcam`, 끊김 0.25초, 받는 주소 기본 루프백) 패킷 처리기만 더한다. 읽힌 패킷은 사람이나 얼굴이 없어도 모두 `UsableFrame`이다(추적기가 돌고 있다는 뜻이다). 변환은 메인 스레드의 `TryReadLatest`에서 한다. `Mirror`(아래)는 생성자와 속성으로 바꾼다.
- `WebcamPacket.TryRead`(수신 스레드): 매직 `VLWC`, 버전 2, 알려진 표시 비트(이미지 좌표는 몸이 있을 때만), 소스 ID가 어댑터의 것과 같은지, 몸 점 수와 블렌드셰이프 수가 표시와 맞는지, 길이가 꼭 맞는지(남는 바이트 포함)를 본다. 하나라도 틀리면 예외 없이 버린다. 값은 거르지 않는다(변환이 거른다). 할당이 없다. 받는 버퍼는 2048바이트라 가장 긴 패킷(1285바이트)보다 길게 잘린 데이터그램이 맞는 패킷으로 보이지 않는다.
- `WebcamFrameConverter`(메인 스레드): 점 → 뼈 표(`BoneMap`), 좌표계와 거울, 신뢰도, 얼굴 칸, 나쁜 값 처리를 한다. EditMode에서 따로 테스트한다.

**점 → 뼈 표:** 부모부터 적었다. 각 뼈의 정규화 로컬 회전은 표의 부모 뼈의 정규화 세계 회전에 대한 상대값이다.

| 뼈 | 부모 | 세우는 점 | 방법 |
| --- | --- | --- | --- |
| `Spine`, `Chest` | `Hips`, `Spine` | 두 어깨(11, 12), 보이면 두 엉덩이(23, 24) | 몸통 세계 회전을 둘이 절반씩 나눈다. 어깨선(오른쪽 − 왼쪽)이 T자세의 +X로 정확히 가고, 두 엉덩이의 visibility·presence가 모두 0.5 이상이면 엉덩이 가운데 → 어깨 가운데 선이 기울기(앞뒤 숙임)를 준다. 엉덩이가 보이지 않으면 T자세 어깨선에서 가장 작게 돌린 회전이다 |
| `Left/RightUpperArm` | `Chest` | 어깨 → 팔꿈치(11→13, 12→14) | 화면 안 방향은 이미지 좌표가 있으면 그것에서(아래 "팔의 화면 안 방향"), 깊이(카메라 축)는 절반으로 줄인 방향(아래 "팔 깊이")으로, T자세 방향(왼쪽 -X, 오른쪽 +X)에서 가장 작게 돌린 회전(비틀림 0) |
| `Left/RightLowerArm` | `UpperArm` | 팔꿈치 → 손목(13→15, 14→16) | 같다 |
| `Left/RightHand` | `LowerArm` | 손목, 검지, 새끼(15·19·17, 16·20·18) | 아래팔 방향을 그대로 잇고, 새끼 → 검지가 T자세의 +Z(손바닥 아래)로 가게 아래팔 축 둘레로만 굴린 회전. 손목은 신뢰도에만 쓴다(#229, 아래 "손") |
| `Neck`, `Head` | `Chest`, `Neck` | 얼굴 변환 행렬 | 행렬의 회전을 가슴 기준으로 바꾼 뒤 둘이 절반씩 나눈다 |

- 표에 없는 뼈는 identity와 신뢰도 0이다. 그중 `Hips`, `UpperChest`, 두 `Shoulder`와 다리(`AlwaysUntracked`)는 "추적하지 않음"으로 표시한다(ADR-0005, 위 "표준 모션 프레임"). 클린업이 대기 자세(T자세에 선 상체와 다리)로 채운다. 손가락, 눈, 턱은 표시하지 않는다(가림처럼 이전 회전을 지킨다).
- **하체(#224, ADR-0005):** 다리(허벅지, 정강이, 발, 발가락)는 늘 추적하지 않음이다. 표시 없이 신뢰도 0으로 보내면 클린업이 "새 소스가 한 번도 믿지 않은 뼈"로 바꾸기 전 회전을 붙잡고(위 "클린업"의 "소스가 바뀌면") 리타기터도 이전 회전을 유지해, 녹화 입력에서 웹캠으로 바꾼 순간의 하체(벌린 다리, 웅크린 무릎)가 웹캠이 도는 내내 남는다. 표시하면 클린업이 선 자세를 만든다. 선 자세로 넘어가는 것은 클린업의 소스 전환 섞기(1초)다. 기본 두 BVH 클립의 다리는 T자세에서 많아야 정강이 159°라 1초 섞기의 가장 빠른 프레임이 8°다(이전 방식의 경위와 수치는 [입력 전환 섞기 기록](Evidence/2026-12-17-console-input-switch/blend-length.md)). 웹캠만으로 시작하면 첫 프레임부터 선 자세다. 클린업 뒤 다리 신뢰도가 1이라 원본 발 디딤 판정(아래 "리타기팅"의 "발 높이를 모르는 입력")이 `Known`이 되고, T자세 발목은 원본 바닥에 있어 두 발을 디딘다.
- **엉덩이:** 위치는 추적하지 않음이고 값은 NaN이다. 웹캠은 믿을 만한 엉덩이 위치를 내지 못하고, 패킷의 세계 좌표는 원점이 엉덩이 가운데라서 이동을 싣지 않는다. 클린업이 원점, 선 높이 (0, 0.92, 0)에 둔다(정규화 리그가 서 있는 높이 `MotionFrame.StandingHipsHeight`). 클린업을 끄면 리타기터와 VMC 출력은 유한하지 않은 위치를 받지 않고 이전 위치를 지키고, 포즈 패킷은 원점의 선 높이로 보낸다(아래 "포즈 패킷").

**좌표계와 거울 가정:** 사람은 카메라를 보고 서 있고, 카메라 영상은 뒤집지 않았다(위 "UDP 패킷"). 그래서 MediaPipe의 `left_*` 점은 그 사람의 왼쪽(화면 오른쪽, x > 0)이다. 몸 점은 x 화면 오른쪽, y 아래, z 화면 안쪽이고, 얼굴 변환 행렬은 카메라 공간(x 오른쪽, y 위, z 카메라 쪽)이다. 아바타의 정규화 공간은 +Z 정면, 왼쪽 -X, Y 위다.

- 거울 켬(`Mirror = true`, 기본): 사람이 오른팔을 들면 아바타도 오른팔을 든다. 몸 점 (x, y, z)는 (-x, -y, -z), 얼굴 축 (x, y, z)는 (-x, y, z)가 된다.
- 거울 끔: 아바타가 사람의 거울상이다(사람이 오른팔을 들면 아바타는 왼팔). 왼쪽·오른쪽 점과 `Left`·`Right` 블렌드셰이프를 바꾸고 X 부호를 되돌린다.
- 회전은 엔진 호출(`LookRotation` 등) 없이 직접 만든다. 퇴화한 입력에서 엔진이 경고를 찍지 않게 하려는 것이다.

**팔 깊이(#227):** MediaPipe 세계 좌표는 든 팔을 이미지가 허락하는 것보다 카메라 쪽으로 크게 기울인다. 그대로 따르면 아바타의 아래팔이 앞으로 눕고 손이 턱 앞으로 모인다. 그래서 어댑터는 두 팔 마디(어깨 → 팔꿈치, 팔꿈치 → 손목)의 깊이 성분에 `ArmDepthScale`(0.5)을 곱한 뒤 방향을 잡는다. 카메라 공간에서 곱하고 부모 회전은 그 뒤에 푼다. 화면 평면 안의 팔과 카메라를 곧게 가리킨 팔은 방향이 그대로다. 몸통은 줄이지 않는다. 0.5는 한 사람, 한 카메라, 한 테이크에서 이미지로 짐작한 기울기에 맞춰 고른 값이라 다른 구도에서는 다시 잴 수 있다([팔 깊이 기록](Evidence/2026-12-18-webcam-arm-depth/results.md)).

**팔의 화면 안 방향(#233):** 패킷에 이미지 좌표가 있으면 팔 마디(어깨 → 팔꿈치, 팔꿈치 → 손목)의 화면 안 방향은 이미지 좌표에서 받는다. 화면 안 길이와 깊이는 세계 좌표의 것을 그대로 쓰고 깊이에 위의 `ArmDepthScale`을 곱한다. 이미지 x에는 영상의 가로세로비를 곱해 세로와 같은 단위로 만든다. MediaPipe 세계 좌표는 팔을 이미지 평면 안에서도 이미지와 다른 쪽으로 틀어, 그대로 따르면 아바타의 손이 옷깃 높이로 내려가고 팔꿈치가 몸 쪽으로 붙는다. 이미지 좌표가 없거나(이전 추적기, 합성 패킷), 유한하지 않거나, 두 점이 거의 겹치면 세계 좌표의 방향을 쓴다. 손 위치 보정(위 "리타기팅"의 "손 위치")은 그 뒤에 그대로 돈다. 남는 손목 높이 차이는 아바타의 목 길이와 팔 길이 비 때문이다. 두 테이크에서 잰 전후는 [화면 안 방향 기록](Evidence/2026-12-19-webcam-image-direction/results.md)에 있다.

**손(#229):** 손은 손목에서 꺾지 않고 아래팔 방향을 잇는다. 검지·새끼 점에서는 손의 굴림만 받는다. MediaPipe 세계 좌표의 손 점이 손을 이미지보다 크게 안쪽으로 눕혀, 그대로 따르면 어깨가 좁은 무대 아바타의 손끝이 턱 앞에서 만나기 때문이다. 손목을 젖히거나 굽힌 손은 보이지 않는다. 남는 차이는 사람이 손목을 바깥으로 젖힌 만큼이다. 실제 테이크 두 개에서 잰 전후는 [웹캠 손 기록](Evidence/2026-12-18-webcam-hand/results.md)에 있다.

**체형과 손 위치(#229, #231):** 리타기팅은 마디의 방향을 옮긴다. 무대 아바타는 사람보다 어깨에 비해 머리가 커서, 방향만 옮기면 사람이 손목을 어깨 바깥, 얼굴 옆에 둔 자세도 아바타에서는 손가락이 턱과 뺨 앞에 온다. 그래서 리타기터가 손을 아바타 제 얼굴 옆으로 옮기고(위 "리타기팅"의 "손 위치"), 웹캠 어댑터는 이 일을 하지 않는다.

**비틀림 한계:** 두 점은 뼈 축 둘레 회전을 정하지 못한다. 위팔과 아래팔은 T자세 방향에서 가장 작게 돌린 회전이라 축 둘레 비틀림이 0이다. 손의 굴림(검지·새끼 점)은 손 뼈에 실리므로 아래팔의 비틀림이 손목에서 한꺼번에 보인다. 몸통도 엉덩이가 보이지 않으면 어깨선만으로 세워 앞뒤 숙임이 0이다.

**신뢰도:** 표의 뼈는 그 뼈를 세운 점들의 visibility와 presence 중 가장 작은 값이다(0\~1, 몸통은 엉덩이를 썼을 때만 엉덩이 점도 넣는다). 얼굴 행렬로 세운 `Neck`, `Head`는 행렬이 정상이면 1이다. 낮은 신뢰도도 회전은 그대로 싣는다. 무엇을 믿을지는 클린업이 정한다(이슈 #165). 화면 밖 팔은 신뢰도 대신 추적하지 않음으로 표시한다(아래).

**화면 밖 팔(#218):** 웹캠은 보통 상체만 찍어서, 내린 팔은 팔꿈치나 손목이 화면 아래로 나간다. MediaPipe는 화면 밖 점도 위치를 짐작해 내지만 presence를 낮춘다. Pose Landmarker(full)로 잰 값은 화면 밖 손목 0.05\~0.36, 화면 아래 엉덩이 0.14\~0.24였고, visibility는 0.2\~0.6에 머물렀다. 화면 안의 점은 둘 다 0.9 안팎이었다. 공식 문서는 두 값을 "[0, 1] 확률"이라고만 적는다. 가림으로 두면 이런 팔은 클린업이 마지막으로 믿은 자리(화면 가장자리를 지난 옆 방향)에 붙잡거나, 처음부터 한 번도 믿지 못해 T자세로 남는다. 그래서 어댑터가 팔 하나(위팔, 아래팔, 손)를 묶어 화면 밖인지 정하고, 화면 밖이면 그 세 뼈를 추적하지 않음으로 표시한다(ADR-0005).

- 팔꿈치·손목 presence 중 작은 값이 0.5 아래(`ArmOutOfFramePresence`)면 화면 밖, 0.6 이상(`ArmInFramePresence`)이면 화면 안이다. presence는 이 추적기의 값이라 판정은 어댑터에 남는다. 몸이 없는 패킷은 상태를 바꾸지 않는다.
- 화면 밖 팔의 세 뼈는 identity와 신뢰도 0이고 표시된다. 클린업이 대기 자세(위팔이 T자세에서 몸의 평면으로 75도 아래, 아래팔·손은 곧게)로 1초에 걸쳐 섞어 내린다.
- 다시 화면 안에 들면 표시가 풀리고, 클린업이 붙잡힌 뼈처럼 다시 믿을 때(0.6) 보이던 쉬는 자세에서 0.3초 × max(1, 각 / 90°)(165°면 0.55초)에 걸쳐 추적한 자세로 섞는다(ADR-0006). visibility가 몇 프레임 늦게 0.6을 넘어도 같다. 시간은 클린업의 읽기 시계다.
- 시작부터 팔을 내리고 있으면 첫 프레임부터 쉬는 자세다(클린업은 보인 것이 없는 뼈를 섞지 않는다).
- 화면 안에서 가려진 팔(presence는 높고 visibility만 낮다)은 표시하지 않는다. 클린업이 가림으로 붙잡는다. 화면 안인 팔은 위 규칙 그대로의 값이다.

**얼굴 칸:** 얼굴이 있는 패킷에서만 `HasData`가 true다. 얼굴이 없으면 얼굴 칸을 비우고(`FaceFrame.Clear`), `Neck`·`Head`는 마지막 정상 회전과 신뢰도 0이다.

- 블렌드셰이프 순서(`FaceFrame.BlendShapes`)는 ARKit 이름 52개를 서수(대소문자 구분 알파벳) 순으로 놓은 것이다: 0 `browDownLeft`, 1 `browDownRight`, … 50 `noseSneerRight`, 51 `tongueOut`. 목록은 `FaceFrame.BlendShapeNames`에 있다. MediaPipe가 내는 51개가 0\~50 자리, 내지 않는 `tongueOut`이 마지막이다.
- 자리는 이름으로 찾는다. 패킷 순서(`WebcamPacket.BlendShapeNames`, `webcam_stream.BLENDSHAPE_NAMES`)의 `_neutral`은 버리고, 패킷에 없는 이름(`tongueOut`)은 0이다. 값은 0\~1로 자른다.
- `HeadRotation`: 얼굴 변환 행렬의 회전(Y, Z 열만 쓰고 크기와 이동은 버린다)을 위 축 가정으로 바꾼 정규화 세계 회전이다. 행렬이 나쁘면 지킨 `Head`의 세계 회전이다.
- `Gaze`(머리 공간 단위 벡터): 두 눈의 `eyeLookIn/Out/Up/Down` 블렌드셰이프를 평균해, 1일 때 옆으로 30°, 위아래로 20°인 방향이다.

**헤더:** 시퀀스는 패킷의 시퀀스, t0(`SourceTime`)은 추적기 기기의 벽시계(카메라 프레임 읽기가 끝난 때)를 초로 바꾼 값이다. t1은 무대 기기의 `MotionClock`이라 두 시계가 달라 t1 − t0은 뜻을 갖지 않는다. 클린업은 t0의 차이만 쓴다.

**나쁜 값:** 표의 뼈를 세울 점이 없거나(몸 없음, 얼굴 없음), 좌표·visibility·presence가 유한하지 않거나, 두 점이 거의 겹치거나(0.1 mm 안) 방향 둘이 거의 나란해 회전을 세울 수 없거나, 얼굴 행렬이 유한하지 않거나 크기가 거의 0이면, 그 뼈는 마지막 정상 로컬 회전과 신뢰도 0이다. 정상 값이 아직 없었으면 identity다. 그 뼈의 세계 회전은 부모 세계 회전 × 지킨 로컬 회전으로 다시 세워, 자식 뼈는 그 기준으로 계산해 그대로 신뢰도를 가진다. 유한하지 않은 블렌드셰이프는 그 자리의 마지막 정상 값을 지킨다. 어떤 경우에도 예외와 프레임마다의 할당이 없다(불변식 5).

## 포즈 패킷

역할 세션에서 오퍼레이터가 디렉터에게 보내는 형식이다(pose packet, 버전 1). [ADR-0004](Decisions/0004-pose-packet.md)대로 리타기터가 입힌 프레임(`HumanoidRetargeter.LastFrame`)을 비신뢰 RPC 한 번에 싣는다. 코덱은 `VirtualLive.Network.PosePacketCodec`(`Assets/VirtualLive/Network/`)이고 Fusion을 모른다. 지터 버퍼(아래 "원격 포즈")가 이 코덱으로 읽고, 역할 세션(아래)이 이 코덱으로 써서 RPC로 보낸다. 모든 값은 리틀 엔디언이다.

| 바이트 | 형식 | 값 |
| --- | --- | --- |
| 4 | ASCII | 매직 `VLPP` |
| 1 | uint8 | 버전 `1`. 다르면 버린다 |
| 1 | uint8 | 표시: `0x01` 클린업이 메운 프레임(`IsFilled`), `0x02` 얼굴 있음. 다른 비트가 켜져 있으면 버린다 |
| 1 | uint8 | 오퍼레이터 입력의 소스 상태(`MotionSourceStatus`: 0 `Waiting`, 1 `Receiving`, 2 `Stalled`, 3 `Stopped`). 그 밖이면 버린다 |
| 1 + n | 문자열 | 소스 ID 길이 n(0\~16)과 출력 가능한 ASCII(0x20\~0x7E) n바이트 |
| 4 | uint32 | 시퀀스. 오퍼레이터가 보낼 때마다 1씩 늘린다. 입력의 `Sequence`는 싣지 않는다 |
| 8 | int64 | t0, 입력의 `SourceTime`을 마이크로초로(입력 기기 시계) |
| 8 | int64 | t1, 오퍼레이터가 받은 시각 `ReceiveTime`을 마이크로초로(`MotionClock`) |
| 2 × 3 | int16 × 3 | 엉덩이 위치 x, y, z. 1 mm 단위, ±32.767 m에서 자른다. 유한하지 않으면(클린업을 끈 웹캠 입력처럼 위치가 없으면) 원점의 선 높이 (0, 0.92, 0)(`PosePacketCodec.MissingHipsPosition`). 0으로 쓰면 받는 아바타가 바닥으로 내려앉는다 |
| 7 | 비트 56개 | 뼈마다 "보냄" 비트. 비트 i(바이트 i/8의 비트 i%8)가 `HumanBodyBones` i다. 55번 이후 비트는 0이어야 한다 |
| 실린 뼈마다 4 | uint32 | 회전 smallest-three(아래) |
| 실린 뼈마다 1 | uint8 | 신뢰도 1\~255를 0\~1로 |
| 얼굴이 있으면 52 | uint8 × 52 | 블렌드셰이프(`FaceFrame.BlendShapes` 순서) 0\~255를 0\~1로 |
| 얼굴이 있으면 4 | uint32 | 머리 회전 smallest-three. 유한하지 않으면 identity |
| 얼굴이 있으면 2 × 2 | int16 × 2 | 시선 방위각 atan2(x, z)를 ±180°, 앙각 asin(y)를 ±90°로. 0이거나 유한하지 않은 벡터는 정면(+Z) |

- **smallest-three(32비트):** 비트 31\~30이 가장 큰 성분의 번호(x, y, z, w = 0\~3), 비트 29\~20, 19\~10, 9\~0이 나머지 셋을 번호 순으로. 쓰기 전에 정규화하고, 가장 큰 성분이 양수가 되게 부호를 뒤집어 q와 −q가 같은 비트가 된다. 나머지 셋은 ±1/√2를 −511\~511 격자(간격 1/√2 ÷ 511)로 반올림해 0\~1022로 적는다. 0이 정확히 표현돼 identity가 그대로 돌아온다. 읽을 때 가장 큰 성분은 √(1 − 셋의 제곱합)이고 결과를 다시 정규화한다(깨진 바이트도 단위 쿼터니언이 된다).
- **싣는 뼈:** 신뢰도가 0보다 크고(유한) 회전이 유한하며 0 쿼터니언이 아닌 뼈만 싣는다. 나머지는 "보냄" 비트를 끄고, 받는 쪽에서 identity와 신뢰도 0이 된다. 실린 뼈의 신뢰도는 반올림해 0이 되면 1(1/255)로 적어 실린 뼈가 신뢰도 0으로 돌아오지 않는다.
- **받은 프레임:** `Sequence`는 패킷 시퀀스, `SourceTime`과 `ReceiveTime`은 오퍼레이터의 t0과 t1이다. 같은 맥에서 `MotionClock`이 같으므로 디렉터가 t1을 그대로 두면 지연 표시(t1 → t4)가 "오퍼레이터 수신 → 디렉터 렌더"를 잰다. 얼굴 표시가 꺼져 있으면 얼굴 칸을 비운다(`FaceFrame.Clear`).
- **버리는 바이트:** 길이(남는 바이트 포함), 매직, 버전, 모르는 표시 비트, 소스 상태, 소스 ID(길이 16 초과, 출력할 수 없는 바이트), 마스크의 55번 이후 비트, 실린 뼈의 신뢰도 0 중 하나라도 틀리면 `TryRead`가 false를 돌려주고 받는 프레임을 건드리지 않는다. 예외를 던지지 않는다(불변식 5). 쓰기(`TryWrite`)는 버퍼가 작거나 소스 ID가 위 규칙에 맞지 않으면 false다.
- **할당:** 쓰기와 읽기 모두 호출하는 쪽의 버퍼(`Span<byte>`)와 `MotionFrame`만 쓰고 할당하지 않는다. 읽기는 소스 ID가 받는 프레임의 것과 다를 때만 문자열 하나를 만든다(`PosePacketCodecTests.WriteAndRead_DoNotAllocate`).

**크기:** 머리 41바이트 + 소스 ID, 실린 뼈마다 5바이트, 얼굴 60바이트다.

| 경우 | 바이트 |
| --- | --- |
| 모든 뼈(55) + 얼굴, 소스 ID `bvh-recorded` | 388 |
| 모든 뼈, 얼굴 없음, 소스 ID `bvh-recorded` | 328 |
| 가장 큰 패킷: 소스 ID 16바이트, 모든 뼈, 얼굴(`MaxPacketSize`) | 392 |
| RPC 데이터(`PosePayload`: 길이 4 + 고정 버퍼 392, 아래 "역할 세션"). Fusion이 잰 `RpcInvokeInfo.PayloadSize` | 396 |
| RPC 한도(Photon Fusion 2.1.4 `RpcAttribute.MaxPayloadSize`, `Fusion.Runtime.dll` 상수) | 512 |

SDK가 있으면 `Tests.PlayMode.Fusion`의 `PosePacketPayloadTests`가 SDK의 실제 상수와 비교한다. SDK 없이 도는 EditMode 테스트는 512를 옮겨 둔 값과 비교한다.

**오차:** 회전은 균일 무작위 쿼터니언 10만 개(시드 184)에서 최대 0.227°(기준 0.5°)다. 블렌드셰이프와 신뢰도는 0.5/255 이하, 엉덩이 위치는 0.5 mm 이하, 시선은 0.01° 아래, t0·t1은 1 µs 이하다(`PosePacketCodecTests`).

## 원격 포즈

원격 무대(디렉터)가 받은 포즈 패킷을 매 `Update` 고른 자세로 펴는 입력이다. `VirtualLive.Network.RemotePoseMotionSource`(`Assets/VirtualLive/Network/`)가 `IMotionSource` 하나로 지터 버퍼와 보간을 맡고, Fusion을 모른다. 그래서 원격 무대는 다른 입력처럼 클린업, 리타기팅, 표정, 보정, 송출을 그대로 쓴다(불변식 1). RPC로 받아 넣는 일은 아래 "역할 세션"이 한다.

- **넣기:** `Push(패킷 바이트, t5)`. 어느 스레드에서 불러도 된다(잠금 하나). t5는 받는 쪽이 패킷을 받은 `MotionClock` 시각이고, 코덱 밖에서 찍어 넘긴다. 바이트를 붙잡지 않고 바로 해석한다.
- **버퍼:** 고정 64칸(30 fps에서 약 2초)에 해석한 `MotionFrame`을 오퍼레이터 t1 순서로 둔다. 처음에 만든 프레임만 돌려 쓰고 할당하지 않는다. 버리는 것은 깨진 바이트, 중복(같은 패킷 시퀀스나 같은 t1), 꽉 찼을 때의 가장 오래된 것이다(`Discarded`). t1이 이미 재생 시각을 지난 패킷은 늦은 것으로 버린다(`Late`). 시퀀스가 이미 받은 것보다 작으면 순서가 바뀐 것으로 세고(`Reordered`, 시퀀스는 오퍼레이터의 송신 카운터, 감아 도는 것 포함) 늦지 않았으면 t1 자리에 넣는다.
- **메운 프레임:** ADR-0004대로 오퍼레이터는 메운 프레임을 보내지 않는다(아래 "역할 세션"의 `PoseSendGate`). 그래도 표시가 켜진 패킷이 오면 세기만 하고(`Filled`) 버퍼에 넣지 않으며 끊김 판정도 새로 하지 않는다. 메운 프레임은 마지막 실제 프레임의 t1과 자세를 되풀이해 새 정보가 없고, 원격 쪽 클린업이 끊김을 스스로 메운다.
- **재생 시각:** `지금 − 지연`이다. 지연은 `전송 바닥 + PlayoutDelay`다. 전송 바닥(`TransitFloor`)은 최근 64개 패킷의 t5 − t1 중 가장 작은 값으로, 흔들림이 없을 때의 전송 시간이다. 같은 맥이라 두 시계가 같아 t5 − t1이 오퍼레이터 수신에서 원격 수신까지의 실제 시간이다. 클라우드 경로의 전송 시간(수십 ms)을 미리 알 수 없어서, 목표 지연을 t1에서 바로 세면 거의 모든 패킷이 늦는다. `PlayoutDelay`는 바닥 위에 더 기다리는 시간이고, 기본(0 이하)은 자동으로 패킷 간격의 2배다. 패킷 간격(`FrameInterval`)은 이웃한 시퀀스의 t1 차이를 지수 평균(가중치 0.1)해 1/30초에서 시작한다. 그래서 흔들림이 바닥에서 패킷 간격 2개 안이면 늦지 않고, 하나를 잃어도 다음 것이 제때 와서 그 사이를 보간한다.
- **지연이 바뀔 때:** 바닥이나 `PlayoutDelay`가 바뀌어도 재생 시각을 건너뛰지 않는다. 지연이 늘 때는 재생을 90% 속도로 늦추고(`LagGrowRate` 0.1), 줄 때는 102% 속도로 당긴다(`LagShrinkRate` 0.02). 늦추는 쪽이 늦은 패킷을 막는 쪽이라 빠르게 둔다. 재생 시각은 뒤로 가지 않는다. 첫 프레임을 내기 전에는 목표 지연을 그대로 쓴다.
- **잠깐 빌 때:** 재생 시각이 가장 새 패킷을 지나려 하면(잃은 패킷의 다음 것이 아직 안 옴) 재생 시각을 그 패킷에 붙잡는다. 다음 패킷이 오면 거기서부터 이어 가서, 한 읽기에 밀린 만큼 따라잡지 않는다. 붙잡는 동안 지연이 늘고, 그 증가는 `PlayoutDelay` 하나까지다. 그보다 오래 비면 재생 시각이 다시 흘러가고 끊김은 클린업이 메운다(0.1초 뒤 메운 프레임, 돌아오면 0.3초 섞기). 늘어난 지연은 위의 102% 속도로 돌아간다(패킷 간격 2개면 약 3.3초).
- **보간:** 재생 시각을 사이에 둔 두 패킷 a, b를 가중치 w = (재생 − t1a) / (t1b − t1a)로 섞는다. 둘 다 신뢰도가 0보다 큰 뼈는 회전을 짧은 쪽으로 slerp하고 신뢰도를 선형으로 섞는다. 한쪽에만 있는 뼈는 섞지 않고 그쪽의 회전과 신뢰도를 쓴다. 엉덩이 위치, 블렌드셰이프는 선형, 머리 회전과 시선은 slerp다. 얼굴이 한쪽에만 있으면 그쪽 얼굴을 쓴다. t0과 t1도 같은 w로 선형으로 섞는다. 시퀀스는 가까운 쪽 패킷의 것이다.
- **외삽하지 않는다:** 재생 시각이 가장 새 패킷을 지났으면 그 패킷을 한 번 그대로 내고, 그 뒤로는 새 패킷이 올 때까지 `false`다. 이유는 "클린업"의 "외삽하지 않는다"와 같다. 버퍼가 비었거나 재생 시각보다 이른 패킷이 없어도(시작 직후) `false`이고, 받는 프레임을 건드리지 않는다. 지난 읽기와 같은 두 패킷, 같은 w면 새것이 없으니 `false`다.
- **읽은 프레임의 시각:** t0·t1은 오퍼레이터의 값(위 보간대로 섞은 값)이다. 같은 맥이라 시계가 같아, 원격 무대의 지연 표시(t1 → t4)가 "오퍼레이터 수신 → 원격 렌더"를 잰다([measurement.md](Guides/measurement.md) "원격 지연"). 섞은 t1은 재생 시각과 같다. 흔들림이 없으면 읽은 프레임은 같은 시각의 입력 자세이고 t1이 지금보다 정확히 지연만큼 이르다(`RemotePoseMotionSourceTests`, 시각 오차 0.4 µs: 패킷의 µs 반올림). 프레임의 `SourceId`는 이 입력의 ID(기본 `remote`)이고, 오퍼레이터 입력의 소스 ID와 상태는 `OperatorSourceId`, `OperatorStatus`로 따로 읽는다.
- **통계(`Stats`):** 받은 수(`Received`, 해석된 패킷 모두), 버린 수(`Discarded`), 늦은 수(`Late`), 메운 프레임 수, 순서 바뀐 수, 버퍼 깊이(읽을 때 재생 시각보다 앞선 패킷 수)의 평균과 최대와 마지막 읽기의 값(`Depth`), 가장 높은 시퀀스가 오를 때 건너뛴 시퀀스 수(`Skipped`, 뒤늦게 그 틈을 채운 패킷은 순서 바뀜으로 세므로 잃은 수 ≈ `Skipped` − `Reordered`, #189), 가장 새 패킷의 t5(`LastArrivalTime`), 그 전송 시간(`LastTransit`), 전송 바닥. `ResetStats`로 센 값을 지운다(`Depth`는 남는다).
- **상태:** 다른 입력과 같은 규칙이다. 쓸 수 있는 패킷(메운 프레임이 아닌 것)이 아직 없으면 `Waiting`, 마지막 쓸 수 있는 패킷의 t5 뒤 `StallTimeout`(기본 0.25초, UDP 어댑터와 같다)이 지나면 `Stalled`, `Dispose` 뒤에는 `Stopped`이고 넣기와 읽기가 아무것도 하지 않는다. 늦게 온 패킷도 연결이 살아 있다는 뜻이라 `Receiving`으로 센다.
- **흔들림 흉내(`PacketImpairment`):** 받는 쪽에서 넣는 흔들림이다(이슈 #19 결정 5). 송신기의 결함 단계처럼 sudo 없이 테스트와 데모에서 매번 같은 조건을 만들지만, Photon 클라우드 경로의 실제 흔들림은 아니다(그것은 `Tools/net_impair.py`, 아래 "역할 세션"의 실제 흔들림). `RemotePoseMotionSource.Impairment`에 넣으면 `Push`한 패킷을 고정 128칸에 복사해 두고, 받은 시각에 `Delay` + 균일 흔들림(±`Jitter`, 0 아래로 내려가지 않음)을 더한 시각에 내준다. `Loss` 확률로 잃고, `Reorder` 확률로 `ReorderDelay`(기본 50 ms)만큼 더 붙잡아 뒤 패킷이 앞지르게 한다. 시드(`new PacketImpairment(seed)`, `Reset(seed)`)가 같으면 같은 타임라인이다. 내준 시각이 그 패킷의 t5다. 내주기는 읽기와 상태 확인 때 한다. 프리셋(#188) `none`, `lan`(20 ms ±5 ms), `wifi`(50 ms ±20 ms, 1%), `bad`(150 ms ±50 ms, 5%)를 `ApplyPreset`으로 건다. 프리셋은 순서 바꿈을 따로 넣지 않는다(패킷 간격보다 큰 흔들림이 실제 길처럼 순서를 바꾼다). `net_impair.py`의 프리셋과 같은 숫자이고, 역할 요청의 `impairment`로 디렉터에 건다(아래 "역할 세션").
- 프레임마다 할당하지 않고(흉내를 거칠 때도), 어떤 바이트에도 예외를 던지지 않는다(불변식 5). 읽기는 소스 ID가 바뀔 때만 문자열 하나를 만든다(코덱).

**확인(EditMode, `RemotePoseMotionSourceTests`):** 가짜 시계 위에서 오퍼레이터가 30 fps로 보내고(뼈마다 다른 주기의 흔들림, 한 프레임 최대 13.66°), 패킷이 t1 + 30 ms에 닿고, 원격 무대가 30 fps로 읽는다. 흉내 시드는 185다.

| 조건 | 결과 |
| --- | --- |
| 흔들림 없음 | 매 읽기 입력과 같은 자세(0.04° 아래, float 각도 측정의 바닥), t1은 정확히 30 + 66.7 ms 이르다 |
| ±20 ms 흔들림(`Delay` 20 ms, `Jitter` 20 ms), 12초 | 한 프레임 회전 변화 최대 13.61°(입력 13.66°), 늦은 패킷 0, 버퍼 깊이 평균 1.42·최대 2 |
| 5% 잃음, 5% 순서 바꿈(± 10 ms 흔들림), 22초 | 잃음 29, 순서 바뀜 28, 늦은 패킷 0. 한 프레임 회전 변화 최대 13.92°(입력의 1.019배, 잠깐 빈 뒤 102% 속도로 지연을 줄이는 동안) |
| 0.5초 끊김 | `false` 13번(끊긴 구간 밖 0), `Stalled`를 거쳐 돌아온 뒤 `Receiving`, 같은 시각의 입력 자세와의 오차 최대 0.497°(두 패킷 사이 현의 오차와 양자화), 끝에 지연이 목표(96.7 ms)로 돌아옴 |

## 역할 세션

모션 오퍼레이터와 카메라 디렉터가 Photon Fusion 2 Shared 모드 세션 하나에 붙어 같은 장면을 다룬다(이슈 #19). 오퍼레이터는 지금 데모 그대로 입력, 클린업, 리타기팅, 송출을 돌리고, 입힌 자세를 포즈 패킷(위 "포즈 패킷")으로 보낸다. 디렉터의 무대는 입력을 열지 않고 받은 패킷(위 "원격 포즈")으로 두 아바타를 움직인다. 두 클라이언트는 같은 맥에서 돌아 `MotionClock`을 같이 쓴다.

- **어셈블리 게이트:** Fusion을 쓰는 런타임 코드는 `VirtualLive.Network.Fusion`(`Assets/VirtualLive/Network.Fusion/`)에만 있다. SDK가 저장소에 없으므로 이 어셈블리는 `Tests.PlayMode.Fusion`과 같은 define constraint `VIRTUALLIVE_FUSION_SDK2`로만 컴파일되고, 그 심볼은 같은 폴더의 커밋하지 않는 `csc.rsp`에만 있다. 에디터가 뜰 때 SDK가 있으면 `FusionTestsGate`가 두 폴더의 `csc.rsp`를 만들거나 옛 내용을 다시 쓴다([Environment.md](Environment.md) "패키지"). 심볼 이름이 옛 게이트의 `VIRTUALLIVE_FUSION_SDK`와 다른 것은 옛 테스트 `csc.rsp`만 있는 체크아웃에서 테스트가 역할 세션 없이 컴파일되지 않게 하려는 것이다. SDK가 없는 체크아웃에서는 이 어셈블리가 빠지고 나머지 코드와 테스트는 그대로 컴파일되고 돈다. 무대, 콘솔, 입력과 그 아래 어셈블리는 Fusion도 이 어셈블리도 참조하지 않는다(`FusionTestsGateTests`). Fusion 없이 테스트할 부분(역할 요청 읽기 `RoleSessionRequest`, 보낼 프레임 고르기 `PoseSendGate`, 디렉터 입력 `RemoteStageInput`)은 `VirtualLive.Network`에 둔다. RPC를 짜 넣는 Fusion의 IL 위버가 이 어셈블리를 처리하도록 `NetworkProjectConfig.fusion`의 `AssembliesToWeave`에 이름이 있다.
- **붙이기:** `RoleSessionStartup`이 `RuntimeInitializeOnLoadMethod(AfterSceneLoad)`(장면의 Awake 뒤, Start 앞)에서 역할 요청을 읽고, 있으면 장면의 `StageBootstrap` GameObject에 `RoleSession`을 코드로 붙인다. 요청이 없으면 아무것도 하지 않아 지금 데모가 그대로다. 역할 요청은 명령줄 `--role operator|director --session 이름 [--impairment 프리셋] [--net-log 경로]`(빌드)이 먼저이고, 없으면 실행기의 요청 파일 `Logs/demo-role.json`(`{"role": "operator", "session": "이름", "impairment": "프리셋", "netLog": "경로"}`, 뒤의 둘은 없어도 된다, 에디터)이다. 세션 이름은 출력 가능한 ASCII 1\~64자(공백 없음)다. 역할이나 흉내 프리셋이 모르는 값이거나 세션 이름이 틀리면 경고 한 줄을 찍고 역할 세션 없이 돈다. 흉내 프리셋(#188)은 디렉터만 쓴다: `Attach`가 원격 입력의 버퍼에 그 프리셋의 `PacketImpairment`(시드 0, 위 "원격 포즈")를 단다. `none`과 오퍼레이터의 프리셋은 아무것도 하지 않는다.
- **원격 수치 로그(#189):** 디렉터의 요청에 `--net-log 경로`가 있으면 `Attach`가 무대 GameObject에 `NetCheckRecorder`를 붙인다. 리타기터 뒤의 `Update`(실행 순서 120)마다 지터 버퍼와 송출의 지연 표본(`StageOutput.SampleCount`·`LastLatency`, 오퍼레이터 t1 → 원격 t4)을 `VirtualLive.Network.NetCheckLog`에 넘기고, 로그가 1초 창마다 CSV 한 줄(벽시계 Unix 초, 지연 평균·최대, 그 창의 받음·버림·늦음·건너뜀·순서 바뀜·메움, 깊이 평균·최대, Stalled 프레임 수, 전송 바닥·재생 지연·lag)을 쓴다. 숫자는 고정 버퍼에 쓰므로 프레임마다도 줄마다도 할당하지 않고, 파일을 열거나 쓰지 못하면 경고 한 줄을 찍고 로그 없이 돈다(불변식 5, `NetCheckLogTests`). 세션이 없어지면 남은 창을 쓰고 닫는다. `run_demo.py --role-session`이 디렉터에 `Logs/net-director.csv`를 넘기고, `Tools/net_check_table.py`가 `net_impair.py`의 표시로 이 로그를 프리셋별 표로 나눈다([measurement.md](Guides/measurement.md) "흔들림 확인").
- **두 클라이언트 띄우기(#188, 이슈 #19 결정 4):** `python3 Tools/run_demo.py --role-session [--session 이름] [--receive-impairment 프리셋]`. 송신기와 에디터 Play는 보통 데모와 같고, 실행기가 요청 파일에 오퍼레이터 역할을 쓴다. 무대가 준비되면(`[Stage] ready`) 맥용 빌드를 `--role director --session 이름 [--impairment 프리셋] -avatarDirectory … -screen-fullscreen 0 -logFile Logs/demo-director.log`로 새 프로세스 그룹에 띄운다. 세션 이름을 주지 않으면 실행마다 `vl-날짜-시각-임의 4자리`로 새로 만들어 지난 실행의 세션에 섞이지 않는다. 빌드가 없으면 빌드 명령을 알려 주고 아무것도 띄우지 않는다. 디렉터 앱이 끝나면 데모도 끝나고, 끝날 때 디렉터 앱을 SIGTERM으로 멈추고 요청 파일을 지운다. 역할 세션 없이 띄울 때도 남은 요청 파일을 지워 보통 실행이 역할에 묶이지 않는다.
- **실제 흔들림(#188, 이슈 #19 결정 5):** `Tools/net_impair.py`가 이 맥에서 Photon 클라우드 UDP 포트(5055, 5056, 5058, 27000, 27001, 27002)로 나가는 패킷에만 dummynet 지연·흔들림·잃음을 건다(`on 프리셋`, `off`, `status`, sudo, 사람이 돌린다). 프리셋 이름과 숫자는 `PacketImpairment` 프리셋과 같다(lan 20 ms ±5 ms, wifi 50 ms ±20 ms 1%, bad 150 ms ±50 ms 5%). 나가는 쪽에만 걸어 포즈(오퍼레이터 → 클라우드)와 컷(디렉터 → 클라우드)이 각각 한 번 흔들린다. 자기 pf 앵커와 파이프 번호만 쓰고 pf 참조 토큰을 돌려줘 다른 규칙을 건드리지 않는다([Environment.md](Environment.md) "패키지").
- **오퍼레이터:** 무대의 입력과 콘솔을 그대로 쓴다. `RoleSession`의 `LateUpdate`(리타기터 Update 100 다음)가 그 Unity 프레임에 리타기터가 새 프레임을 입혔으면(`HumanoidRetargeter.LastAppliedUnityFrame`) `LastFrame`을 패킷 하나로 보낸다(이슈 #19 결정 2). 클린업이 메운 프레임(`IsFilled`)은 보내지 않고 시퀀스도 쓰지 않는다. 시퀀스는 보낼 때마다 1씩 느는 송신 카운터이고, 패킷의 소스 상태는 오퍼레이터 입력의 `Status`다(`PoseSendGate`). 코덱이 실을 수 없는 소스 ID(17자 이상 등)의 프레임은 보내지 않고 경고를 한 번 찍는다. 세션 상태와 상관없이 무대와 송출은 지금처럼 돈다.
- **RPC:** 정적 RPC 하나 `PoseRelay.RpcPose(NetworkRunner, PosePayload)`, `RpcChannel.Unreliable`, `InvokeLocal = false`(이슈 #19 결정 1). 정적이라 네트워크 오브젝트를 만들지 않고, 세션의 다른 클라이언트 모두에게 가며 보낸 쪽에서는 불리지 않는다. 인자 `PosePayload`는 길이(int)와 고정 버퍼 392바이트(`PosePacketCodec.MaxPacketSize`)인 `INetworkStruct`다. 코덱이 이 버퍼에 바로 쓰고, 받는 쪽도 Fusion이 인자로 읽은 버퍼를 그대로 버퍼에 넣어 우리 코드는 보내고 받을 때 할당하지 않는다. Fusion 2.1.4 SDK 자체는 RPC 하나를 보낼 때 SDK 안에서 GC.Alloc 표본을 2개 이하 남긴다(디버그·릴리스 DLL 같음, 위빙된 `RpcPose` 본문에는 할당 명령이 없다). `RoleSessionTests`·`DirectorCutTests`가 그 상한을 지킨다(#267). 배열 인자는 받을 때마다 새 배열을 만들어 쓰지 않는다. 그래서 패킷 길이와 상관없이 RPC 데이터는 늘 396바이트이고 한도(512)보다 116바이트 작다. 가장 큰 패킷을 실은 RPC에서 Fusion이 돌려준 `RpcInvokeInfo.PayloadSize`가 396바이트이고 결과는 `Sent`다(`RoleSessionTests`).
- **디렉터:** `RoleSession.Attach`가 무대의 `MotionSource`를 `RemoteStageInput`으로 바꾸고 같은 GameObject의 입력 고르기(`MotionInputSelector`)를 지운다. 그래서 디렉터는 입력 송신기를 받지 않고, 입력 고르기가 열었던 입력은 그 컴포넌트가 지워질 때 닫힌다. Build 전이라 무대도 기본 입력을 열지 않는다. RPC가 불리면 그 자리에서 `MotionClock`으로 t5를 찍어(코덱 밖) 길이를 확인하고 `RemotePoseMotionSource.Push`에 넣는다. RPC는 러너가 Unity `Update`에서 패킷을 처리할 때 불리므로 t5에는 소켓에서 받은 뒤 그 처리까지의 시간(한 프레임 안)이 들어 있다. 그 뒤로는 다른 입력과 같이 클린업, 리타기팅, 표정, 보정, 송출이 돈다(불변식 1).
- **컷(#187, 이슈 #19 결정 3 "가"):** 디렉터가 연결된 동안 컷은 디렉터만 바꾸고, 디렉터가 나가면 오퍼레이터가 다시 컷한다. 클립 경계(#205)에서는 어느 무대도 스스로 컷하지 않는다(PR #209 결정 3). 오퍼레이터 무대는 컷이 잠겨 있고, 디렉터 무대는 `Attach`가 `BoundaryCuts`를 꺼 둔다(세션이 끝나면 다시 켠다). 디렉터 무대의 컷은 모두 오퍼레이터에게 가므로, 디렉터 무대가 원격 포즈의 점프를 보고 스스로 컷하면 아무도 고르지 않은 구도가 송출에 나가기 때문이다. 두 무대 모두 발 고정은 처음부터 시작하고, 점프는 디렉터가 손으로 컷하기 전까지 컷 없이 보인다. `RoleSessionTests.Attach_Director_StageDoesNotCutAtAClipBoundary`가 디렉터 무대에서 경계는 보되 컷하지 않고 콘솔은 잠기지 않음, 세션이 끝나면 다시 켜짐을 본다.
  - **디렉터:** `RoleSession`이 무대가 `Ready`가 되면 그 `StageCameraDirector.ShotChanged`를 듣는다(무대를 다시 만들면 새 디렉터를 다시 듣는다). 컷마다 번호를 하나 올리고 그때의 `MotionClock`을 찍어(`DirectorCutBeacon`, `VirtualLive.Network`) 바로 보낸다. 지금 구도를 0.5초마다, 그리고 인원이 늘 때 다시 보낸다. 그래서 늦게 들어온 클라이언트도 0.5초 안에 지금 구도를 받고, 오퍼레이터는 디렉터가 아직 있음을 안다. 아무도 컷하지 않았어도 디렉터 무대의 지금 구도를 알린다. 디렉터 자신의 콘솔은 잠그지 않는다.
  - **RPC:** 정적 RPC `CutRelay.RpcCut(NetworkRunner, CutCommand)`, `RpcChannel.Reliable`, `InvokeLocal = false`. `CutCommand`는 구도(int), 컷 번호(uint), 디렉터의 컷 시각(double)인 `INetworkStruct`이고 RPC 데이터는 16바이트다. 포즈는 다음 포즈가 대신하므로 잃어도 되지만(비신뢰), 컷은 한 번 바뀐 상태라 잃으면 다음 알림(0.5초)까지 두 화면이 다른 구도를 보인다. 그래서 재전송하고 순서를 지키는 신뢰 채널에 싣는다. `[Networked]` 구도 값은 네트워크 오브젝트(프리팹 등록과 스폰)가 필요하고, 이 세션은 네트워크 장면과 오브젝트 없이 돈다(위 "끊김"). 늦게 들어온 클라이언트는 `[Networked]` 대신 반복 알림으로 받는다. 알림은 0.5초마다 16바이트라 대역이 거의 들지 않는다.
  - **오퍼레이터:** 받은 구도가 무대가 모르는 값(`StageShot`에 없음)이면 경고를 한 번 찍고 버린다(`UnknownShots`, 예외 없음). 아니면 잠금(`RemoteCutLock`, `VirtualLive.Network`)을 잡고 무대의 컷 잠금 표시(`CutsLocked`)를 켜고 그 구도로 `Cut`한다. 잠긴 동안 `Update`마다 무대 구도가 디렉터의 구도와 다르면 다시 `Cut`한다(무대를 다시 만들어 첫 구도로 돌아갔을 때). 잠금은 세션 인원이 줄 때(0.5초마다 세는 인원, 위 "끊김") 바로 풀린다. 남은 사람이 디렉터면 다음 알림이 다시 잠근다. 명령이 2초(`RemoteCutLock.DirectorTimeout`, 알림 넷) 동안 없어도 풀린다. 디렉터가 나가지 않고 사라지면(프로세스가 죽음) 클라우드가 인원에서 빼는 데 훨씬 오래 걸리기 때문이다. 인원을 세기 전에 명령이 먼저 오면(들어온 직후) 명령을 믿고 잠근다. 세션이 실패하거나 끝나거나 `RoleSession`이 지워지면 잠금을 푼다.
  - **컷 지연:** 오퍼레이터는 이미 디렉터를 따르던 중에 받은 새 컷마다, 디렉터의 컷 시각에서 자기 송출 카메라가 그 구도를 처음 그린 렌더의 끝(t4, `endCameraRendering`에서 `IsOnAir`)까지를 잰다(`RoleSession.CutLatency`, 정의는 [measurement.md](Guides/measurement.md) "컷 지연"). 들어온 뒤 처음 받은 구도는 시작 시각이 오퍼레이터가 없던 때라 재지 않는다. RPC는 러너가 Unity `Update`에서 불리고 브레인은 `StageLateUpdate`에서 움직이므로, 받은 컷은 같은 프레임의 렌더에 보인다.
- **역할 세션 상자(`RoleOverlay`, #187):** `Attach`가 무대 GameObject 아래에 만드는 화면 오른쪽 아래의 상자다. 지연 표시, 콘솔과 같은 테마(`.vl-panel`, `.vl-role-session`)와 1080p 기준 패널이다. 역할(오퍼레이터·디렉터), 세션 상태(시작 전, 연결 중, 연결됨, 연결 못 함, 끊김), 상대 인원, 누가 컷하는지를 보인다. 디렉터는 원격 지연(오퍼레이터 t1 → 디렉터 t4, 위 "원격 포즈", 무대의 `StageOutput.Latency`로 오른쪽 위 지연 표시와 같은 값)의 평균·최대를, 오퍼레이터는 컷 지연의 평균·최대를 보인다. 글은 모두 미리 만들어(지연 글은 콘솔의 `CleanupSection.PrepareTexts`) 갱신이 할당하지 않는다. 콘솔의 칸이 아닌 것은 콘솔이 이미 1080p 화면 높이를 거의 채워 칸을 더하면 아래가 화면 밖으로 나가기 때문이다. 화면 UI라 Unity 창에만 있고 Syphon 화면에는 없다(위 "송출"의 "보내는 그림").
- **콘솔:** 디렉터 콘솔의 입력 칸 소스는 `remote:<오퍼레이터 소스 ID>`(첫 패킷 전에는 `remote`)이고 상태는 원격 입력의 것이다. 이 ID는 오퍼레이터가 입력을 바꿀 때만 새 문자열이 되고, 읽은 프레임도 같은 ID를 가진다. 입력 칸은 같은 소스라도 ID 문자열이 바뀌면 다시 쓴다. 입력 고르기가 없으니 입력 버튼은 꺼진다. `Attach`가 무대의 원격 입력 표시(`MotionIsRemote`, 위 "무대")를 켜서, 디렉터 콘솔에는 결함 칸과 입력 칸의 "다시 열기" 버튼·안내가 없다(#188, PR 결정). 오퍼레이터 콘솔은 그대로다.
- **끊김:** 러너는 무대와 다른 GameObject에 있어, 서버가 끊겨 Fusion이 러너를 지워도 무대는 남는다. App ID가 없으면 경고 한 줄(값은 찍지 않는다)을 찍고 세션 없이 돈다(`Failed`). 연결 실패도 경고 한 줄과 `Failed`이고 다시 붙지 않는다. 상대가 들어오고 나가는 것은 0.5초마다 세션 인원(`SessionInfo.PlayerCount`)으로 본다. 네트워크 장면 없이 시작한 러너에는 `OnPlayerJoined`/`OnPlayerLeft`가 오지 않고 `ActivePlayers`가 나간 사람을 지우지 않기 때문이다(Fusion 2.1.4). 상대가 나가면 로그를 남기고 세션에 남는다. 서버가 끊기면 `Ended`가 된다. 어느 경우에도 예외를 던지지 않는다. 디렉터의 원격 입력은 새 패킷이 없어 0.25초 뒤 `Stalled`가 되고, 무대는 클린업이 메우는 마지막 자세를 유지한다(불변식 5). 오퍼레이터의 무대와 송출은 세션과 상관없이 돈다.

**컷 확인(`Tests.PlayMode.Fusion`의 `DirectorCutTests`, App ID나 아바타가 없으면 건너뜀):** 한 프로세스에 무대 둘(아바타 포함, 무대마다 Cinemachine 출력 채널을 나눠 각 브레인이 제 카메라만 본다)과 러너 둘을 붙인다. 디렉터가 먼저 들어와 `LowAngle`로 컷한 뒤 오퍼레이터가 들어오면, 오퍼레이터 무대가 `LowAngle`이 되고 카메라 칸이 잠긴다(늦게 들어온 클라이언트). 디렉터가 컷 12번을 0.3\~0.45초 간격으로 하면 오퍼레이터 구도가 매번 같아진다. 그때의 컷 지연을 잰다. 모르는 구도 값(99)은 버려지고 구도와 잠금이 그대로다. 잠긴 오퍼레이터 콘솔과 디렉터 콘솔의 틱, 두 역할 세션 상자의 갱신은 할당하지 않는다. 디렉터의 `RoleSession`을 지우면 오퍼레이터의 잠금이 인원을 세는 0.5초 간격 안에서 풀리고 오퍼레이터가 다시 컷한다. 한 프로세스로 잰 컷 지연과 잠금이 풀리기까지의 시간은 [디렉터 컷 기록](Evidence/2026-12-17-director-cut/results.md)에, 같은 맥의 두 프로세스(에디터와 빌드)로 잰 값은 README "잰 것"의 "역할 세션 원격 지연과 네트워크 흔들림"에 있다. Fusion 없는 부분은 EditMode `DirectorCutsTests`, 잠금 표시가 카메라 칸을 끄는 것은 PlayMode `OperatorConsoleTests.Cut_WhileTheStageCutsAreLocked_...`(Fusion 없이)다.

**확인(`Tests.PlayMode.Fusion`의 `RoleSessionTests`, App ID가 없으면 건너뜀):** 한 프로세스에서 러너 둘(오퍼레이터, 디렉터)을 같은 Shared 세션에 붙인다. 프로젝트 설정은 `PeerMode` Single이라 테스트만 설정 사본을 Multiple로 바꿔 `StartGameArgs.Config`로 넘긴다. 오퍼레이터가 매 프레임 같은 자세(모든 뼈, 얼굴, 소스 ID 16바이트로 가장 큰 패킷)를 입히면 디렉터의 `RemoteStageInput`에서 뼈마다 0.5° 안으로 읽히고, 중간에 섞은 메운 프레임은 보내지지 않는다. 오퍼레이터가 나가면 디렉터의 입력이 0.25초 뒤 `Stalled`가 되고, 상대가 나간 것을 보며, 새 자세가 나오지 않는다. 한 번 돌린 실행 수치는 [디렉터 컷 기록](Evidence/2026-12-17-director-cut/results.md)에 있다. 디렉터를 무대에 붙이면 무대 입력이 원격 입력으로 바뀌고 입력 고르기가 연 입력이 닫힌다(`Attach_Director_...`). Fusion 없는 부분은 EditMode `RoleSessionPartsTests`, 콘솔 입력 칸은 PlayMode `RemoteInputConsoleTests`다.

## 불변식

PR 검증과 마일스톤 검토의 기준이다. 어기는 PR은 반려한다.

1. **새 입력은 어댑터 파일 하나로 붙는다.** 새 입력 소스를 붙이려고 표준 프레임, 클린업, 리타기팅, 무대 코드를 고치지 않는다.
2. **입력 어댑터는 표준 모션 프레임만 내보낸다.** 장비별 뼈 이름이나 좌표계는 어댑터 밖으로 새지 않는다.
3. **처리 순서는 위 표 그대로다.** 본 데이터는 렌더 전에 같은 프레임 안에서 확정한다.
4. **런타임 코드는 `UnityEditor`나 Editor 어셈블리를 참조하지 않는다.**
5. **입력이 끊기거나 나빠져도 무대는 예외를 던지지 않고, 프레임마다 할당하지 않는다.** 마지막 자세를 유지하거나 대기 자세로 넘어간다. 받기, 풀기, 바꾸기, 입히기, 보내기는 프레임마다(패킷마다) 미리 만든 버퍼만 쓴다. 예외 하나: Fusion SDK 안의 RPC 전송은 호출당 GC.Alloc 표본 2개 이하를 허용한다(우리 RPC 코드와 코덱은 할당 없음. 테스트 상한이 호출당 2개라 1개 늘어나는 회귀는 놓칠 수 있다. 근거는 "역할 세션"의 RPC, PR #273 결정 1).
6. **플러그인 시스템이나 DI 프레임워크를 만들지 않는다.** 인터페이스 하나와 얇은 어댑터로 충분하다.
7. **비밀 정보와 재배포할 수 없는 파일은 저장소에 없다.**

## 경계

| 경계 | 형식 | 상태 |
| --- | --- | --- |
| 입력 프로세스 → Unity | UDP joint stream(위 "UDP 패킷", 기본 39600), [ADR-0001](Decisions/0001-motion-input-wire-format.md) | 코덱·BVH 송신기·BVH 어댑터 있음 |
| 입력 프로세스 → Unity(MVN 형식) | UDP MVN 실시간 스트림 자세 메시지 02(`MXTP02`, big-endian, 분절 23개 × 32바이트, 기본 9763). 같은 녹화 클립을 BVH 송신기의 결함 단계 뒤에서 이 형식으로 바꾼다. 송신 쪽 매핑과 축 가정은 `Tools/mvn_udp_sender.py` 머리 설명, 받는 쪽은 아래 "MVN 어댑터" | `Tools/mvn_udp_sender.py`, `Tools/mvn_stream.py`, `Tools/mvn_receive.py`, MVN 어댑터(아래 "MVN 어댑터"), 무대 연결(`run_demo.py --input mvn`, 위 "운영자 콘솔"의 입력 고르기) 있음 |
| 입력 프로세스 → Unity(VMC 형식) | OSC 1.0 over UDP(기본 39539). 프레임마다 `/VMC/Ext/OK 1`, `/VMC/Ext/T`, `/VMC/Ext/Root/Pos`, 뼈마다 `/VMC/Ext/Bone/Pos`(`HumanBodyBones` 이름, Unity 좌표계 정규화 로컬 회전)를 1500바이트 이하 번들 여러 개로 보낸다. 같은 녹화 클립을 BVH 송신기의 결함 단계 뒤에서 이 형식으로 바꾸고, 가림은 그 뼈의 `Bone/Pos`를 뺀다. 송신 쪽 매핑과 축 가정은 `Tools/vmc_udp_sender.py` 머리 설명 | `Tools/vmc_udp_sender.py`, `Tools/vmc_osc.py`, `Tools/vmc_receive.py`, 교차 고정값(`Tools/make_vmc_fixture.py`), VMC 어댑터(위 "VMC 어댑터", 기본 39539, 받는 주소 기본 루프백), 무대 연결(`run_demo.py --input vmc`, 위 "운영자 콘솔"의 입력 고르기) 있음 |
| 웹캠 추적기 → Unity | UDP webcam stream(`VLWC`, 버전 2, 위 "UDP 패킷", 기본 39700). MediaPipe Pose Landmarker 세계 좌표 33점과 visibility·presence, 같은 점의 이미지 좌표와 영상 가로세로비, Face Landmarker 블렌드셰이프 52개와 얼굴 변환 행렬을 그대로 보낸다. 매핑과 좌표계 변환은 어댑터가 한다 | `Tools/webcam_tracker.py`, `Tools/webcam_stream.py`, `Tools/fetch_webcam_models.py`, 합성 고정값(`Assets/Tests/EditMode/Fixtures/make_webcam_fixture.py`), 웹캠 어댑터(위 "웹캠 어댑터", 기본 39700, 소스 ID `webcam`, 받는 주소 기본 루프백) 있음. 무대 연결(`run_demo.py --input webcam`, 위 "운영자 콘솔"의 입력 고르기, 결함 제어 없음) 있음. 이 맥의 내장 카메라로 돌렸고 버전과 결과는 [Environment.md](Environment.md) "웹캠 추적기 가상 환경"(이슈 #167), 무대까지 이은 것은 M4 시연(Evidence `2026-12-18-m4-demo`)에 있다 |
| 운영자 콘솔 → 녹화 모캡 송신기 | 결함 제어. 루프백 UDP(기본 39601, `--control-port`)에 ASCII 명령 한 줄, 응답 한 줄(위 "UDP 패킷"의 결함 켜기·끄기, "운영자 콘솔"의 결함 칸) | `SenderFaultControl`, `Tools/sender_control.py` 있음 |
| Unity → OBS | Syphon(KlakSyphon), 무대 카메라만(아래 "송출") | `StageOutput` 있음. 같은 프로세스의 Syphon 클라이언트로 받는 테스트 있음 |
| Unity → VMC 받는 도구 | OSC 1.0 over UDP(기본 127.0.0.1:39539, 기본 꺼짐). 리타기터가 입힌 Unity 프레임마다 `/VMC/Ext/OK 1`, `/VMC/Ext/T`, `/VMC/Ext/Root/Pos`, 신뢰도가 있는 뼈마다 `/VMC/Ext/Bone/Pos`(`HumanBodyBones` 이름, 정규화 로컬 회전)를 1500바이트 이하 번들 여러 개로 보낸다(위 "송출"의 "VMC 출력") | `VmcMotionOutput` 있음. VMC 어댑터로 되받아 같은 자세인지 보는 테스트 있음. 장면에는 없음 |
| 무대 클라이언트 ↔ 원격 클라이언트(같은 맥, Photon 클라우드 경유) | Photon Fusion 2 Shared 모드. 오퍼레이터가 리타기터가 입힌 프레임을 포즈 패킷(`VLPP`, 버전 1, 위 "포즈 패킷", 모든 뼈와 얼굴 388바이트)으로 비신뢰 RPC(`RpcChannel.Unreliable`, 한도 512바이트)에 싣는다. 메운 프레임은 보내지 않는다. [ADR-0004](Decisions/0004-pose-packet.md) | 코덱 `PosePacketCodec`, 지터 버퍼와 보간 `RemotePoseMotionSource`, 받는 쪽 흔들림 흉내 `PacketImpairment`(위 "원격 포즈", 모두 `VirtualLive.Network`, Fusion 참조 없음) 있음. 보내기와 받기 `RoleSession`(위 "역할 세션", `VirtualLive.Network.Fusion`, SDK가 있을 때만) 있음. 디렉터의 컷은 신뢰 RPC(`RpcChannel.Reliable`, `CutCommand` 16바이트, 위 "역할 세션"의 컷)로 오퍼레이터에 가고, 디렉터가 있는 동안 오퍼레이터의 콘솔은 컷하지 않는다(`CutRelay`, `DirectorCutBeacon`, `RemoteCutLock`) 있음. 한 프로세스 러너 둘로 확인. 두 클라이언트 실행기(`run_demo.py --role-session`)와 흔들림 스크립트(`net_impair.py`) 있음. 두 프로세스(에디터와 맥용 빌드)와 실제 흔들림의 숫자는 README "잰 것"의 "역할 세션 원격 지연과 네트워크 흔들림", 영상은 Evidence `2026-12-18-role-session`에 있다(이슈 #189) |
