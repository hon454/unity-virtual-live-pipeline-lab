# Unity를 다루는 법

에이전트는 에디터 GUI를 볼 수 없다. 결과를 스스로 확인할 수 있는 방법을 고른다. 명령은 [Environment.md](../Environment.md) "명령"에 있다.

## 처음 클론했을 때

1. 아바타 샘플을 받는다: `python3 Tools/fetch_avatars.py`.
2. Play 모드 테스트로 환경을 확인한다. 데모와 테스트는 Photon SDK 없이 돈다. SDK가 없으면 역할 세션(`Assets/VirtualLive/Network.Fusion/`)과 Fusion 테스트(`Assets/Tests/PlayMode.Fusion/`)만 컴파일되지 않는다.
3. 네트워크 작업을 하거나 Fusion 테스트까지 돌리려면 Photon Fusion SDK를 받아 넣고(`Tools/import_photon_fusion.sh <받은 .unitypackage>`) App ID를 `Tools/Fusion/Realtime Settings`에 넣는다(README "개발 환경"). SDK와 App ID는 저장소에 없다. 받는 일과 App ID는 로그인이 필요해 사람이 한다(`needs-human`).

## 에디터와 batch 모드

- **에디터가 열려 있는지 먼저 본다:** `unity status`. 열려 있으면 `unity recompile`로 컴파일 오류를 받는다. 닫혀 있으면 `unity test`나 batch 모드를 쓴다.
- 같은 프로젝트를 연 에디터가 있으면 batch 모드는 프로젝트 잠금 때문에 실패한다. 사용자의 에디터를 닫지 않는다.
- 워크트리는 각자 `Library/`를 가진다. 처음 열 때 가져오기에 1분 안팎이 걸린다. Claude Code가 만드는 워크트리(`claude --worktree`, 데스크톱 앱의 워크트리 세션, 서브에이전트 워크트리)에는 main 체크아웃의 `Assets/Photon/`(SDK와 App ID가 든 `PhotonAppSettings.asset`)과 역할 세션·Fusion 테스트의 `csc.rsp`가 [`.worktreeinclude`](../../.worktreeinclude)대로 복사돼 온다. 그래서 새 워크트리에서도 batch 모드로 Fusion 테스트가 돈다. main 체크아웃의 `csc.rsp`가 없거나 옛 게이트가 쓴 것(테스트 폴더에만 옛 심볼)이면, 처음 열 때 두 Fusion 어셈블리가 빠진 채 컴파일되고 `FusionTestsGate`가 두 파일을 새로 쓴다. 그 다음 실행부터 역할 세션과 Fusion 테스트가 들어간다. `git worktree add`로 만든 워크트리는 복사되지 않으니 main 체크아웃의 그 파일들을 손으로 복사한다.
- 측정과 촬영은 무엇을 남기느냐에 따라 할 곳이 다르다. 워크트리의 세션들은 같은 CPU, GPU를 나눠 쓴다.
  - **수치 측정**(지연, fps, 처리 시간): main 체크아웃에서만 한다. 다른 세션의 부하가 값에 섞이기 때문이다.
  - **프레임 단위 렌더**(녹화한 입력의 자세를 프레임마다 확정한 뒤 렌더한다): 워크트리에서 해도 된다. 부하가 결과를 바꾸지 않는다. 전후를 같은 시각으로 비교할 때 쓴다(#75). 카메라는 HDR 텍스처(`ARGBHalf`)에 그린 뒤 8비트로 옮긴다(`PlayModeTestSupport.ReadCamera`). URP는 중간 버퍼 형식을 대상 텍스처에서 가져오므로, 8비트 텍스처에 바로 그리면 1을 넘는 밝기가 블룸 전에 잘려 송출 화면과 달라진다(#141).
  - **실시간 녹화**(송신기를 돌리며 Unity 카메라로 담은 GIF): 워크트리에서 해도 된다. 프레임이 빠지거나 한 프레임씩 밀릴 수 있어 조건 칸에 적는다([Evidence](../Evidence/README.md) "규칙"). OBS로 찍는 시연 영상은 사람이 찍는다.

## 코드와 에셋

- 이 프로젝트의 코드는 `Assets/VirtualLive/` 아래에 두고 네임스페이스는 `VirtualLive`로 시작한다. 어셈블리 구성은 [ARCHITECTURE.md](../ARCHITECTURE.md) "코드 지도"를 따른다.
- 장면, 프리팹, 설정은 코드로 만든다. 런타임에 생성하거나 에디터 스크립트(`Assets/VirtualLive/Editor/`)로 만든다. `.unity`, `.prefab`, `.asset` YAML을 손으로 고치지 않는다. 손으로 고쳐야만 하면 batch 모드로 열어 오류가 없는지 확인한다.
- `.meta` 파일은 원본과 함께 커밋하고 지우지 않는다. 파일을 옮길 때 `.meta`도 함께 옮긴다. GUID가 바뀌면 참조가 끊긴다.
- `Library/`, `Temp/`, `Logs/`는 고치지 않는다. 패키지 소스를 읽을 때만 `Library/PackageCache/`를 연다.
- 패키지는 `Packages/manifest.json`에 버전을 고정해 넣는다. git URL은 태그를 붙인다. 넣은 뒤 컴파일과 스모크 테스트를 돌리고 [Environment.md](../Environment.md)의 패키지 표를 고친다.
- macOS 권한 창(카메라, 화면 기록, 로컬 네트워크)이 뜨면 대신 누르지 않는다. `needs-human`으로 멈춘다.

## 테스트

- EditMode 테스트는 `Assets/Tests/EditMode/`, PlayMode 테스트는 `Assets/Tests/PlayMode/`에 둔다. Photon Fusion을 참조하는 테스트만 `Assets/Tests/PlayMode.Fusion/`에 둔다. Fusion을 참조하는 런타임 코드는 `Assets/VirtualLive/Network.Fusion/`에만 둔다. 두 어셈블리는 SDK가 있을 때만 컴파일된다([Environment.md](../Environment.md) "패키지"). EditMode와 PlayMode 테스트가 함께 쓰는 자료(테스트가 아닌 코드)는 같은 파일을 두 벌 두지 않고 `Assets/Tests/Shared/`(`Tests.Shared`)에 둔다.
- 순수 로직(데이터 형식, 필터, 패킷 직렬화)은 EditMode로, Unity 런타임이 필요한 것(아바타, 렌더링, 네트워크 러너)은 PlayMode로 테스트한다.
- 화면을 확인할 때는 고정 카메라를 RenderTexture로 렌더링해 PNG로 저장한다. 사용자의 화면을 녹화하지 않는다.
- PlayMode 테스트의 PNG 저장과 연속 프레임 폴더(`FreshFrameDir`, `SaveFramePng`), 셰이더 컴파일 대기, 고정값 녹화 읽기와 보내기(`Recording`, `SendAndWaitApplied`, `RecordingSender`), 틱마다 넣는 재생(`LoadRecordingFrames`, `SteppedSource`), 받는 아바타 파일 확인, batch 모드의 UI 패널 그리기(`RenderOffscreenPanels`), 비어 있는 포트(`FreeUdpPort`, `PortBlocker`), 콘솔 붙이기(`AddConsole`), 무대 아바타의 뼈(`Bone`)는 `Assets/Tests/PlayMode/PlayModeTestSupport.cs`의 도우미를 쓴다. 새 테스트에 같은 코드를 다시 쓰지 않는다.
- 테스트는 송신기의 기본 포트(입력 39600, 결함 제어 39601)를 쓰지 않는다. 사람이 띄운 송신기와 에디터가 그 포트를 쓴다. 무대의 기본 입력을 여는 테스트는 `OpenDefaultMotion`에 입력 고르기의 여는 함수(`MotionInputSelector.Find(MotionInputSelector.DefaultInput).Open`)를, `MotionPort`에 `FreeUdpPort()`를 넣거나 Build 전에 `MotionSource`를 넣고, 운영자 콘솔은 `AddConsole`로 붙여 결함 칸이 비어 있는 포트에 묻게 한다.
- 기록용 프레임 단위 렌더(Explicit, `Category("Evidence")`) 중 무대 전체를 그리는 것은 `EvidenceCaptureTests`에 모은다. 비교 표와 함께 그리는 그림(`FootLockComparisonTests`, `ConsoleToggleTests` 등)은 그 측정 테스트 곁에 둔다.
- 할당이 없음은 `Assert.That(() => …, Is.Not.AllocatingGCMemory())`(GC.Alloc 프로파일러 기록)로 단언한다. `using UnityEngine.TestTools.Constraints;`와 `using Is = UnityEngine.TestTools.Constraints.Is;`를 함께 쓰고, 다른 별칭(`AllocIs` 등)이나 `using Is = NUnit.Framework.Is;`는 두지 않는다. 0이 아닌 상한과 비교할 때(Fusion RPC)는 `Tests.Shared`의 `GcAllocCounter.Samples`로 표본 수를 센다. `GC.GetAllocatedBytesForCurrentThread()` 차이는 이 런타임에서 `byte[100000]`에도 0이라 할당을 잡지 못하므로 쓰지 않는다(#267). 처음 한 번만 하는 초기화는 재기 전에 돌려 둔다.
- 테스트 어셈블리 여럿이 함께 쓰는 자료(VMC 도구 데이터그램 `VmcToolDatagram`, 한 프레임 회전 변화 상한 `MotionTestLimits.StepLimit`, `GcAllocCounter`)는 `Tests.Shared`에서 가져온다. 사본을 테스트 파일에 다시 두지 않는다.
- `unity test`는 컴파일이 실패하면 결과 파일을 새로 쓰지 않는다. 실행하기 전에 지난 결과 파일을 지운다.
- 받는 파일(아바타 샘플)이 필요한 테스트는 파일이 없으면 `Assert.Ignore`로 건너뛰고 받는 명령을 알려 준다.
