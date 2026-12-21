# 개발 환경

이 문서는 지금 유효한 사실만 둔다. 값이 바뀌면 덮어쓰고, 경위는 커밋 메시지에 남긴다.

## 도구

| 도구 | 버전 | 비고 |
| --- | --- | --- |
| macOS | Apple Silicon(arm64) | |
| Unity Editor | 6000.7.0f1 (arm64) | `/Applications/Unity/Hub/Editor/6000.7.0f1`, CoreCLR 끔 |
| Unity CLI | 1.0.1 | `~/.unity/bin/unity` |
| Python | 3.15.2 | 송신기와 추적기 |
| Git LFS | 3.7.1 | 대상은 [.gitattributes](../.gitattributes) |
| OBS Studio | 33.0.3 | Homebrew cask `obs`. Syphon 수신 플러그인(`mac-syphon.plugin`) 기본 포함 |
| ffmpeg | 9.0.2 | Homebrew `ffmpeg`. 시연 편집기(`Tools/demo_edit/`)가 부르고, 웹캠 대신 넣는 영상도 이것으로 찍는다([demo-recording.md](Guides/demo-recording.md)) |
| Google Chrome | 159.0.8154.108 | 진행판 이력 되살리기(`Tools/board_history/render.py`)가 헤드리스로 띄워 되살린 페이지를 찍는다 |

## 패키지

호환 확인은 Unity 6000.7.0f1, URP 17.7.0에서 했다. "컴파일"은 batch 모드에서 오류 없이 어셈블리가 만들어진 것, "Play 모드"는 [`Assets/Tests/PlayMode/`](../Assets/Tests/PlayMode/)의 스모크 테스트가 통과한 것이다.

| 패키지 | 버전 | 설치 방법 | 컴파일 | Play 모드 | 확인한 날 |
| --- | --- | --- | --- | --- | --- |
| UniVRM (`com.vrmc.gltf`, `com.vrmc.vrm`) | 0.131.5 | git URL 태그 `v0.131.5` | 통과 | 통과(Seed-san 런타임 불러오기, Humanoid 뼈, URP MToon10 머티리얼, 30프레임. VRM 0.x인 100Avatars 5개도 1.0으로 바뀌어 열림) | 2026-12-16 |
| KlakSyphon (`jp.keijiro.klak.syphon`) | 1.0.4 | npm 범위 레지스트리 `jp.keijiro` | 통과 | 통과(카메라 캡처 30프레임. `StageOutputTests`: 무대 카메라를 1920×1080으로 보내고 같은 프로세스의 `SyphonClient`가 받음) | 2026-12-16 |
| Photon Fusion 2 | 2.1.4 (Build 2500) | `Tools/import_photon_fusion.sh`로 `.unitypackage`를 가져옴(커밋 안 함) | 통과(경고만 있음) | 통과(Single 모드 NetworkRunner 시작과 틱 진행. Shared 모드는 Photon 서버에 붙어 틱 진행, `NetworkSharedSmokeTests`) | 2026-12-17 |
| Cinemachine (`com.unity.cinemachine`) | 3.1.8 | Unity 레지스트리 | 통과 | 통과(`StageTests`: 구도 3개 사이 컷 전환, 출력 카메라 렌더) | 2026-12-16 |
| Unity Toon Shader (`com.unity.toonshader`) | 0.16.1-preview | Unity 레지스트리(의존 `com.unity.film-internal-utilities` 0.20.0-preview가 따라옴, 샘플은 가져오지 않음) | 통과 | 통과(`StageTests`: AvatarSample_A·C 재질 7개씩을 `Toon/Toon`으로 바꿔 Forward+에서 그림, 외곽선 패스, 셰이더 지원. `ToonMaterialConverterTests`) | 2026-12-17 |
| Unity Test Framework | 1.9.0 | 에디터 내장 버전 | 통과 | | 2026-12-16 |

### 웹캠 추적기 가상 환경

`Tools/webcam/.venv`(gitignore)에 [requirements.txt](../Tools/webcam/requirements.txt)를 깐다. 나머지 `Tools/`는 표준 라이브러리만 쓴다. 이슈 #167에서 이 맥(macOS 27.2.1, 내장 FaceTime HD 카메라)에서 확인했다.

| 항목 | 버전 | 확인 |
| --- | --- | --- |
| Python | 3.15.2 (Homebrew) | `python3 -m venv`로 가상 환경 |
| mediapipe | 1.4.0 | 휠 `py3-none-macosx_11_0_arm64`, 오류 없이 깔림 |
| opencv-contrib-python | 5.1.0.95 | 휠 `cp37-abi3-macosx_15_0_arm64` |
| numpy | 2.5.5 | 휠 `cp315-macosx_14_0_arm64` |
| 모델 | `face_landmarker.task`, `pose_landmarker_full.task` | `python3 Tools/fetch_webcam_models.py`, SHA-256 일치 |

- 함께 깔리는 패키지: absl-py, matplotlib, sounddevice, pillow 등 16개. 시연 편집기는 그중 pillow(13.0.0, matplotlib가 끌어옴)로 겹칠 그림을 그린다.
- 카메라 권한은 추적기를 띄운 앱이 받는다. 다른 앱 안의 터미널에서 돌리면 그 앱에 묻는다. 이슈 #167에서는 에이전트 앱 안의 터미널에서 돌려 그 앱에 권한을 줬다. 녹화하는 날 데모(`run_demo.py --demo-script`)도 권한을 받은 앱에서 띄워야 하고, 그 앱에 디렉터 컷용 손쉬운 사용 권한도 준다. 첫 실행은 권한 창 때문에 카메라를 열지 못하고 끝나니 한 번 더 돌린다.
- 30초 실행(`Tools/webcam/.venv/bin/python Tools/webcam_tracker.py --duration 30`, 사람이 카메라 앞에서 고개와 팔을 움직임): 29초 동안 878프레임(30.3 fps), 얼굴과 몸을 잡은 비율 모두 100%, 캡처→보냄 평균 25.3 ms, 최대 103.4 ms(시작 2초째), 처음 3초가 지난 뒤로는 최대 29.1 ms. CPU 위임.

- UniVRM 불러오기 테스트는 받은 샘플을 쓴다. 먼저 `python3 Tools/fetch_avatars.py`를 실행하고, 샘플이 없으면 그 테스트는 건너뛴다(Ignored). URP 프로젝트에서는 MToon이 `VRM10/Universal Render Pipeline/MToon10` 셰이더로 자동으로 바뀐다.
- 무대 아바타는 불러올 때 MToon10에서 Unity Toon Shader로 바뀐다(`StageAvatarLoader`, #131). 그래서 `MToonOutlineRenderFeature`는 `PC_Renderer`, `Mobile_Renderer`에서 뗐다(뗀 메뉴는 할 일이 끝나 #30에서 지웠다). UniVRM 기본 경로로 불러온 MToon10 아바타(`AvatarPackageSmokeTests`의 Seed-san)는 이제 외곽선이 그려지지 않는다.
- UTS 외곽선은 URP Depth Priming이 꺼져 있어야 보인다([Known issues](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/com.unity.toonshader/Documentation~/Known-issue.md)). 두 렌더러 모두 `m_DepthPrimingMode: 0`(꺼짐)이고 `StageTests`가 확인한다.
- UTS 셰이더는 코드가 이름(`Toon/Toon`)으로, UniVRM은 MToon10을 이름으로 찾는다. 빌드에는 `Assets/VirtualLive/Stage/Resources/ShaderKeep/`의 재질이 두 셰이더와 쓰는 키워드 변형을, 세트 재질의 틀(URP Lit)과 함께 남긴다. 변환기의 키워드를 바꾸면 메뉴 `VirtualLive/Build/Write Shader Keep Materials`(batch 모드: `-executeMethod VirtualLive.Editor.PlayerBuild.WriteShaderKeepMaterials`)로 다시 쓴다. 맞지 않으면 `PlayerBuildTests`가 깨지고 빌드가 멈춘다.
- UniVRM은 VRM 1.0 패키지(`com.vrmc.vrm`)만 넣었다. VRM 0.x 파일도 이 패키지가 불러올 때 1.0으로 바꾼다. 0.x 전용 `com.vrmc.univrm`은 넣지 않았다.
- Photon Fusion 2.1.4의 요구 사항에는 Unity 6.3.x까지만 적혀 있지만([SDK 다운로드](https://doc.photonengine.com/fusion/current/getting-started/sdk-download)) 6.7에서 컴파일과 Single 모드 실행을 확인했다. Shared 모드는 무료 등급 App ID로 Photon 서버(리전 kr)에 붙어 5초 안에 시작하고 틱이 진행되는 것을 확인했다(`NetworkSharedSmokeTests`, 에디터에서 실행). 이 테스트는 로컬 `PhotonAppSettings`에 App ID가 없으면 건너뛴다. Host 모드는 확인하지 않았다.
- Fusion SDK는 Photon에 로그인한 브라우저로만 받을 수 있다. 로그인 없이 받으면 HTML 페이지가 온다.
- Fusion을 처음 가져올 때 `NetworkProjectConfig.fusion`, `PhotonAppSettings.asset`을 만드는 `InitializeOnLoad`가 오류를 찍는다. 두 파일은 만들어지고, 프로젝트를 다시 열면 오류가 나지 않는다.
- Fusion은 컴파일할 때 Unity 6.7 분석기 경고(`UAL0010`, `UAC0005`)와 `PlayerSettings.allowUnsafeCode` 폐기 경고를 낸다. SDK 코드라 고치지 않는다.
- `Assets/Photon/`은 `.gitignore`에 있고 `NetworkProjectConfig.fusion`만 커밋한다. App ID가 들어가는 `PhotonAppSettings.asset`은 커밋되지 않는다. App ID를 넣는 곳은 README "개발 환경"에 있다. Claude Code가 만드는 새 워크트리에는 `.worktreeinclude`가 main 체크아웃의 이 파일들을 복사하고, 그 워크트리에서 batch 모드(`unity test`)로 Shared 스모크 테스트가 통과했다(#147, Claude Code 2.1.118).
- 데모와 Fusion 테스트 밖의 모든 테스트는 SDK 없이 컴파일되고 돈다. Fusion을 참조하는 코드는 두 어셈블리에만 있다: 역할 세션 `VirtualLive.Network.Fusion`(`Assets/VirtualLive/Network.Fusion/`, ARCHITECTURE "역할 세션")과 테스트 `Tests.PlayMode.Fusion`(`Assets/Tests/PlayMode.Fusion/`). 둘 다 define constraint `VIRTUALLIVE_FUSION_SDK2`가 있을 때만 컴파일된다. 그 심볼은 각 폴더의 `csc.rsp`(커밋 안 함)에만 있고, 에디터가 뜰 때 `Fusion.Unity` 어셈블리가 있으면 `FusionTestsGate`가 없거나 내용이 다른 파일을 다시 쓴다. 파일을 쓴 실행에서는 두 어셈블리가 빠지고 다음 실행부터 들어간다. #186 전의 게이트는 테스트 폴더에만 옛 심볼 `VIRTUALLIVE_FUSION_SDK`를 썼다. 그 파일만 있는 체크아웃은 처음 열 때 두 어셈블리가 모두 빠진 채 컴파일되고, 게이트가 두 파일을 새로 쓴다(`OldTestResponseFileAlone_CompilesNeitherAssembly_AndIsRewritten`). 가져오기 스크립트는 다시 여는 단계에서 이 파일들을 만든다. SDK가 없으면 역할 세션이 빠질 뿐 데모는 그대로다.
- 맥용 빌드(`Builds/macOS/VirtualLive.app`)는 빌드한 체크아웃의 `PhotonAppSettings.asset`을 담으므로 App ID가 들어 있다. 빌드는 이 맥에서만 쓰고 저장소(`Builds/`는 `.gitignore`)나 외부에 올리지 않는다. 디렉터로 쓰는 빌드는 SDK와 App ID가 있는 체크아웃에서 만든다. SDK 없이 만든 빌드에는 역할 세션이 없어 디렉터가 되지 못한다.
- `Tools/net_impair.py`는 macOS의 `dnctl`(dummynet 파이프)과 `pfctl`(앵커 `com.apple/virtual-live-net-impair`, 주 규칙의 `dummynet-anchor "com.apple/*"` 아래)을 쓴다. dummynet 파이프에 흔들림 설정이 없어 지연을 나눈 파이프 9개(39611~39619)에 pf 규칙의 `probability`로 고르게 나눈다. pf 규칙 문법은 `pfctl -n`(싣지 않고 검사, root 필요 없음)으로 확인했다(`test_net_impair`, macOS 27.2). sudo로 실제로 건 결과는 [측정 결과](Measurements.md) "원격 지연과 네트워크 영향"에 있다(이슈 #189).
- SDK를 지울 때는 `Assets/Tests/PlayMode.Fusion/csc.rsp`와 `Assets/VirtualLive/Network.Fusion/csc.rsp`도 지운다. 남아 있으면 그 어셈블리가 컴파일 오류를 낸다.
- 역할 세션의 정적 RPC(`PoseRelay`)는 Fusion IL 위버가 짜 넣는다. 위버는 `NetworkProjectConfig.fusion`의 `AssembliesToWeave`에 있는 어셈블리만 처리하므로 거기에 `VirtualLive.Network.Fusion`을 넣어 커밋했다. SDK를 다시 가져와 이 설정이 기본값으로 돌아가면 RPC가 짜이지 않는다.
- 플레이어 설정의 `FUSION_*` 심볼은 Fusion이 넣은 것이 커밋돼 있어 SDK가 없어도 정의된다. 그래서 게이트로 쓰지 않는다.
- KlakSyphon의 `SyphonServer`는 프레임 끝(`WaitForEndOfFrame`)에 텍스처를 게시한다. batch 모드(`unity test`)에서는 프레임 끝이 오지 않고 카메라도 그려지지 않는다. 그래서 `StageOutputTests`는 카메라를 직접 그리고 게시를 내부 필드(`SyphonServer._plugin`)로 부른다. 패키지를 올리면 이 테스트부터 확인한다.
- `SyphonClient.ServerName`에 이름만 주면 앱 이름으로 읽힌다. 서버를 고를 때는 `SyphonServerDirectory`가 주는 "앱 이름/서버 이름"을 쓴다.
- batch 모드는 UI Toolkit 패널도 그리지 않는다. 지연 표시의 기록 이미지는 테스트가 내부 함수(`UIElementsRuntimeUtility.RepaintPanels`, `RenderOffscreenPanels`)로 RenderTexture 패널을 그려 만든다. 함수가 없어지면 그 테스트는 건너뛴다.
- OBS에서 받기: 소스 추가 → Syphon 클라이언트 → 서버 `[Unity] VirtualLive Stage`(빌드에서는 앱 이름 `VirtualLive`). 무대 장면을 Play하면 서버가 생긴다.

## 명령

프로젝트 루트에서 실행한다. `PATH`에 `~/.unity/bin`이 없으면 `source ~/.unity/env`.

| 하려는 일 | 명령 |
| --- | --- |
| 에디터가 이 프로젝트를 열고 있는지 확인 | `unity status` |
| 열린 에디터에서 다시 컴파일하고 오류 받기 | `unity recompile .` |
| Play 모드 테스트(에디터가 닫혀 있을 때) | `unity test --mode PlayMode -o Logs/playmode-results.xml .` |
| Edit 모드 테스트 | `unity test --mode EditMode -o Logs/editmode-results.xml .` |
| 패키지 받기와 컴파일만(에디터가 닫혀 있을 때) | `/Applications/Unity/Hub/Editor/6000.7.0f1/Unity.app/Contents/MacOS/Unity -batchmode -nographics -quit -projectPath "$PWD" -logFile Logs/batch.log` |
| 에디터 열기 | `unity open .` |
| 받는 아바타 샘플 받기 | `python3 Tools/fetch_avatars.py` |
| Python 테스트 | `python3 -m unittest discover -s Tools` |
| 데모 띄우기(송신기 + 에디터에서 Stage 장면 Play, Ctrl+C로 끝냄) | `python3 Tools/run_demo.py [--input {bvh,mvn,vmc,webcam} | --inputs A,B] [--port P] [--camera N] [--batchmode] [--duration S] [--capture DIR] [--seed N] [--fault-dropout R:S] [--fault-occlusion G:R:S ...] [--fault-jitter G:D[:R:S] ...] [--control-port P]`(`--input mvn`은 MVN 형식 송신기와 무대의 MVN 입력, `--input vmc`는 VMC 형식 송신기와 무대의 VMC 입력, `--input webcam`은 송신기 대신 `Tools/webcam/.venv`의 python으로 웹캠 추적기를 띄우고 결함 옵션이 없음, 포트 기본 bvh 39600·mvn 9763·vmc 39539·webcam 39700. 송신기 결함 제어 포트, 기본 39601, 0이면 열지 않음. `--inputs bvh,vmc`는 송신기 여러 개를 제 기본 포트로 함께 띄우고 운영자 콘솔에서 Play 중에 바꾼다. 결함 제어 포트는 39601, 39602, … 순서. 띄우기 전에 결함 제어 포트가 비었는지 보고, 앞 데모의 송신기가 아직 쥐고 있으면 5초까지 기다린 뒤 그래도 차 있으면 쥔 프로세스를 알리고 아무것도 띄우지 않고 멈춘다) |
| 외부 VMC 도구와 주고받기(이슈 #161) | `python3 Tools/run_demo.py --input vmc --external [--port P]`(송신기 없이 무대가 127.0.0.1의 VMC를 받는다), `python3 Tools/run_demo.py --input webcam --vmc-out [HOST:]PORT`(무대가 VMC로 보낸다, 기본 127.0.0.1:39540), `python3 Tools/vmc_tool_log.py [--port 39539] [--forward 127.0.0.1:39541] [--duration S]`(받은 것을 1초마다 `Logs/vmc-tool-*.jsonl`에 기록). 순서는 [Guides/vmc-tool-check.md](Guides/vmc-tool-check.md) |
| 단계 안내를 띄운 웹캠 확인(대본이 실행 시간을 정함, 단계 시작 시각은 `Logs/demo-guide.log`) | `python3 Tools/run_demo.py --input webcam --guide Tools/demo_scripts/webcam-check.json [--skip-webcam] [--demo-lead S] [--demo-tail S]`(안내는 운영자 콘솔 맨 위 띠에만 나오고 Syphon 화면에는 없다. `--skip-webcam`은 추적기를 띄우지 않는다. 대본 형식과 표는 [demo-recording.md](Guides/demo-recording.md) "웹캠 확인 안내") |
| BVH를 UDP로 보내기(기본 두 클립 반복, 127.0.0.1:39600) | `python3 Tools/bvh_udp_sender.py [--host H] [--port P] [--clip BVH ...] [--speed X] [--duration S] [--start N] [--frames N] [--seed N] [--fault-dropout R:S] [--fault-occlusion G:R:S ...] [--fault-jitter G:D[:R:S] ...] [--fault-log PATH] [--control-port P]` |
| 실행 중인 송신기의 결함을 켜고 끄기(운영자 콘솔 결함 칸 대신 손으로) | 송신기를 `--control-port 39601`로 띄운 뒤 `printf 'vlfc1 set jitter 1' \| nc -u -w1 127.0.0.1 39601` (상태는 `vlfc1 status`) |
| 받은 프레임 수와 간격 통계 | `python3 Tools/joint_stream_receive.py --duration 10` |
| C# 테스트용 패킷 고정값 다시 만들기 | `python3 Tools/make_joint_stream_fixture.py` |
| 리타기팅 테스트용 녹화 고정값 다시 만들기 | `python3 Tools/make_retarget_recording.py` |
| 리타기팅 Evidence 프레임 찍기(녹화를 `Logs/`에 만든 뒤) | `python3 Tools/make_retarget_recording.py --start 360 --count 90 --step 2 --out Logs/retarget-evidence/recording.bytes`, 그다음 `unity test --mode PlayMode --filter Evidence_FirstDance_RendersWideShotFrames -o Logs/evidence-results.xml .` |
| M3 전후 영상 프레임 찍기(구도마다 300장, 녹화를 `Logs/`에 만든 뒤) | `python3 Tools/make_retarget_recording.py --start 180 --count 300 --step 1 --out Logs/m3-demo/recording.bytes`, 그다음 `unity test --mode PlayMode --filter Evidence_M3Demo_RendersShotFrames -o Logs/m3-demo/results.xml .`("전"은 태그 `m2`를 체크아웃한 워크트리에 같은 테스트 메서드를 붙여 돌린다. 조건은 Evidence 연대표) |
| README 맨 위 영상 프레임 찍기(깨끗한 무대 600장, 보정 끔·켬 600장씩, 결함 녹화를 `Logs/`에 만든 뒤) | `python3 Tools/make_fault_recordings.py --seed 0 --start 300 --count 600 --fault-dropout 0.3:1.0 --fault-occlusion left-arm:0.4:1.5 --fault-jitter all:3 --kinds none mixed --out-dir Logs/readme-demo --label <실행 라벨>`, 그다음 `unity test --mode PlayMode --filter Evidence_ReadmeDemo_ -o Logs/readme-demo/results.xml .`(잇는 명령은 Evidence 연대표) |
| 클린업 설정 비교 표(결함 녹화를 쓰고 batch 모드로 재생, 에디터가 닫혀 있을 때) | `python3 Tools/compare_cleanup.py --label <실행 라벨>` |
| 클린업 설정 비교 차트(`results.csv` → `chart.png`, macOS의 `qlmanage`·`sips`를 씀) | `python3 Tools/plot_cleanup_compare.py [--svg <경로>]` |
| 클린업 지연(t1 → t2) 표(실시간 송신기 15조합, batch 모드, 에디터가 닫혀 있을 때, 기록은 main 체크아웃에서만) | `python3 Tools/measure_cleanup_latency.py --label <실행 라벨> [--port P] [--target-fps N] [--kinds ...] [--settings off fill filter] [--count N]` |
| 클립 경계 컷 전후 프레임 찍기(#205, 녹화를 `Logs/`에 만든 뒤) | `python3 Tools/make_boundary_recording.py --out Logs/boundary-cut/after.bytes`, `python3 Tools/make_boundary_recording.py --root-blend --out Logs/boundary-cut/before.bytes`, 그다음 `unity test --mode PlayMode --filter Evidence_LongToShortBoundary_RendersFrames -o Logs/boundary-cut/results.xml .`(프레임은 `Logs/boundary-cut/before/`, `after/`) |
| 발 고정 전후 비교 표와 그림(에디터가 닫혀 있을 때) | `python3 Tools/make_fault_recordings.py --seed 12 --start 3700 --count 800 --kinds none mixed --out-dir Logs/foot-lock --label <실행 라벨>`, 그다음 `unity test --mode PlayMode --filter FootLockComparison_SameRecording_WritesTable -o Logs/foot-lock/results.xml .`(그림은 `--filter Evidence_FootLock_RendersOffAndOnFrames`) |
| 콘솔 스위치 튐 표와 그림(에디터가 닫혀 있을 때) | `python3 Tools/make_fault_recordings.py --seed 12 --start 3800 --count 360 --kinds mixed --out-dir Logs/console-toggles --label <실행 라벨>`, 그다음 `unity test --mode PlayMode --filter ConsoleToggles_SameRecording_DoNotPop -o Logs/console-toggles/results.xml .`(그림은 `--filter Evidence_ConsoleToggles_RendersFrames`) |
| 다리를 추적하지 않는 VMC 도구 입력에서 무릎 편 무대 그림 찍기(PR #291, Explicit 테스트) | `unity test --mode PlayMode --filter Evidence_VmcToolHips_RendersStraightKnees -o Logs/vmc-tool-hips/results.xml .`(그림은 `Logs/vmc-tool-after/`, 조건은 Evidence 연대표) |
| 맥용 플레이어 빌드(에디터가 닫혀 있을 때, `Builds/macOS/VirtualLive.app`, 커밋 안 함) | `/Applications/Unity/Hub/Editor/6000.7.0f1/Unity.app/Contents/MacOS/Unity -batchmode -nographics -quit -projectPath "$PWD" -buildTarget OSXUniversal -executeMethod VirtualLive.Editor.PlayerBuild.BuildMac -logFile Logs/build-mac.log`(에디터 메뉴 `VirtualLive/Build/Build macOS Player`) |
| 흔들림 확인 표(이슈 #189, 디렉터 로그와 `net_impair.py` 표시가 `Logs/`에 쌓인 뒤) | `python3 Tools/net_check_table.py --label <실행 라벨>`(결과 `Logs/net-check/results.md`) |
| 빌드한 앱 띄우기(아바타는 앱에 없어 폴더를 준다) | `Builds/macOS/VirtualLive.app/Contents/MacOS/VirtualLive -avatarDirectory "$PWD/Assets/Avatars/Downloaded"`, 송신기는 따로 `python3 Tools/bvh_udp_sender.py` |
| 역할 세션 데모(에디터 = 오퍼레이터, 맥용 빌드 = 디렉터, 같은 Photon 세션) | `python3 Tools/run_demo.py --role-session [--session NAME] [--receive-impairment {none,lan,wifi,bad}]`(다른 데모 옵션도 함께 준다. 빌드가 없으면 빌드 명령을 알려 주고 멈춘다. 디렉터 창은 화면상 1280×720(픽셀 2560×1440)으로 뜬다. 디렉터 앱 로그 `Logs/demo-director.log`. 끝나면 디렉터 앱을 멈추고 `Logs/demo-role.json`을 지운다) |
| 시연 대본대로 녹화 진행(이슈 #212) | `python3 Tools/run_demo.py --role-session --demo-script Tools/demo_scripts/m5.json [--demo-lead S] [--demo-tail S] [--skip-webcam \| --webcam-video FILE]`(대본의 입력을 함께 띄우고 시각에 맞춰 입력 전환·결함·클린업 단추·디렉터 컷을 넣는다. `--webcam-video`면 웹캠 추적기가 카메라 대신 그 영상을 되풀이해 읽는다(이슈 #259). M4 대본은 `m4.json`. 디렉터 컷은 터미널 앱의 손쉬운 사용 권한이 필요하다. 기록 `Logs/demo-script.log`. 녹화 순서는 [demo-recording.md](Guides/demo-recording.md)) |
| 시연 테이크 편집(이슈 #256, 소리 빼기·칸 외곽선·자막·진행 막대·웹캠 랜드마크 칸, Evidence 영상 규칙으로 한 번 더) | `Tools/webcam/.venv/bin/python Tools/demo_edit/edit_demo.py --take <테이크>.mov --webcam-video <웹캠 원본> --script Tools/demo_scripts/m5.json --captions Tools/demo_edit/m5_captions.json --trim-start S --script-zero S [--webcam-start S] [--font FILE] --out <편집본>.mp4 [--evidence Docs/Evidence/<날짜>-m5-demo/demo.mp4]`(찾는 법은 [demo-recording.md](Guides/demo-recording.md) "편집") |
| 진행판 이력 되살려 그리기(이슈 #296, 세션 기록의 진행판 게시·수정을 다시 적용해 탭 하나를 타임랩스 GIF와 정지 화면으로) | `python3 Tools/board_history/render.py --records <세션 기록 폴더> --slug <진행판 아티팩트 slug> --tab M4 --work <작업 폴더> [--list] [--gif <이름>.gif] [--still-seq N --still <이름>.png]`(`--list`는 그리지 않고 탭의 상태 목록만 찍는다. 작업 폴더는 저장소 밖에 둔다. 페이지가 웹 글꼴을 불러와 네트워크가 필요하다) |
| Photon 클라우드 UDP에 실제 흔들림 걸기(sudo, 사람이 돌린다) | `sudo python3 Tools/net_impair.py on {none,lan,wifi,bad}`, `sudo python3 Tools/net_impair.py off`, `sudo python3 Tools/net_impair.py status`. `--dry-run`은 sudo 없이 돌릴 명령과 pf 규칙만 찍는다. `on`·`off`는 `Logs/net-impair-marks.csv`에 표시를 남긴다(`--marks ''`로 끔) |
| Photon Fusion SDK 넣기(에디터가 닫혀 있을 때) | `Tools/import_photon_fusion.sh <받은 .unitypackage>` |

- `unity open`으로 창이 있는 에디터를 처음 열면 Unity Editor Software Terms 창에서 멈춘다. 사람이 에디터 창에서 한 번 동의하면 그 뒤로는 묻지 않는다. `--batchmode`로 연 에디터는 이 창 없이 열린다.
- batchmode 에디터에서도 `unity command scene open`, `editor.playmode start`, `capture game_view --source camera`가 된다. 데모 실행기의 `--batchmode`가 이 길을 쓴다.
- `unity command`는 `--project-path`를 주면 그 경로를 연 에디터에만 붙는다. 데모 실행기는 모든 명령에 이 프로젝트 경로를 주므로 다른 체크아웃의 에디터를 건드리지 않는다.
- `unity status`는 열린 에디터가 하나도 없으면 실패 코드와 `STATUS_NO_INSTANCES`를 낸다.

`unity test`는 컴파일이 실패하면 결과 파일을 새로 쓰지 않는다. 지난 결과를 읽지 않도록 실행하기 전에 결과 파일을 지운다. batch 모드 로그에서 오류는 `grep -E 'error CS|Exiting' Logs/batch.log`로 찾는다. `[Licensing::Module] Error: Access token is unavailable`는 Personal 라이선스에서 매번 찍히며 실행에는 영향이 없다.
