# ADR-0001: 입력 프로세스는 자기 뼈대를 직접 만든 바이너리로 보내고, Unity 어댑터가 표준 프레임으로 바꾼다

- 상태: 승인됨
- 날짜: 2026-12-16
- 승인: 2026-12-16, 사용자([PR #34 댓글](https://github.com/hon454/unity-virtual-live-pipeline-lab/pull/34#issuecomment-7758517897))
- 관련 이슈: #2

## 맥락

녹화 모캡 송신기(`Tools/`, Python)가 프레임을 UDP로 보내고 Unity가 받아 표준 모션 프레임으로 바꾼다. M4에는 Xsens MVN 형식 송신기와 웹캠 추적기가 같은 경로로 붙는다. 목표는 "새 입력 추가 = 어댑터 파일 1개, 공통 코드 변경 0줄"이다(불변식 1·2). 표준 프레임의 내용(휴머노이드 본 회전, ARKit 블렌드셰이프, 소스 ID, t0, t1, 신뢰도)은 ADR 이전에 정했다. 여기서 정할 것은 두 가지다.

1. 뼈 매핑과 좌표계 변환을 어디서 하는가. 송신기가 BVH 원본 뼈를 그대로 보내고 Unity 어댑터가 매핑할지, 송신기가 표준 형식으로 바꿔 보낼지.
2. 패킷을 무엇으로 만드는가. 직접 만든 바이너리인지, VMC 프로토콜(OSC)인지.

두 갈림길은 엮여 있다. VMC는 Unity 휴머노이드 뼈 이름으로 회전을 보내는 형식이라, VMC를 고르면 송신기가 매핑하는 쪽(1-B)이 된다.

### 업계 관행

장비 업체의 실시간 스트림은 대개 자기 뼈대를 보내고 받는 쪽이 매핑한다. Sony mocopi는 자기가 정의한 관절 27개를 보낸다([mocopi 기술 사양](https://xyn.sony.net/en/developer/technical/mocopi/techspec) "Skeleton Definition"). Rokoko는 Unity 플러그인에서 Humanoid와 `HumanBoneMapping`으로 잇는다([rokoko-studio-live-unity](https://github.com/Rokoko/rokoko-studio-live-unity)). OptiTrack NatNet은 뼈대 설명을 먼저 보내고 그 뒤에 쿼터니언 프레임을 보낸다([NatNet data types](https://docs.optitrack.com/developer-tools/natnet-sdk/natnet-data-types)). Unreal Live Link는 받는 쪽의 Remap 에셋이 뼈 이름을 다시 잇는다([ULiveLinkRemapAsset](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/LiveLinkAnimationCore/ULiveLinkRemapAsset)). 패킷은 업체마다 자기 형식이다(NatNet은 바이너리, Rokoko는 JSON v3). Xsens MVN 형식은 공개 명세 PDF 링크가 확인 시점(2026-12-16)에 404여서 여기서 단정하지 않고 M4 #20에서 명세를 확인한다. VMC는 버튜버 도구 사이의 사실상 표준이고, 보내는 쪽이 `HumanBodyBones`로 매핑한다([VMC Protocol](https://protocol.vmc.info/english)). 이 ADR의 결정은 장비 업체 쪽 관행을 따른다.

## 결정

### 1. 매핑은 Unity 어댑터에서 한다

송신기는 자기 뼈대(관절 이름, 부모, 기준 오프셋)와 관절별 로컬 회전을 자기 좌표계 그대로 보낸다. BVH의 오일러 각은 채널 순서가 파일마다 달라 송신기가 쿼터니언으로만 바꾼다. 관절 이름을 `HumanBodyBones`로 잇는 매핑표, 오른손 좌표계와 센티미터를 Unity 좌표계와 미터로 바꾸는 일, 기준 자세를 정규화 회전으로 바꾸는 일은 Unity 쪽 소스별 어댑터 파일 하나가 한다.

이유는 다음과 같다.

- M4의 Xsens MVN 어댑터는 공개 명세의 패킷을 그대로 받아야 해서 어차피 Unity 어댑터가 장비 뼈를 매핑한다. BVH도 같은 모양이면 "장비 형식 → 어댑터 파일 하나 → 표준 프레임"이 M1부터 한 가지 길로 증명된다. #5의 "BVH 뼈 → Humanoid 매핑표가 어댑터 안에 있다"는 완료 기준과도 맞는다.
- 좌표계와 기준 자세 변환은 틀리기 쉬운 수학이다. C#에 두면 EditMode 테스트로 확인하고 리타기팅과 같은 `Quaternion` 규약을 쓴다. Python에 두면 같은 수학을 두 언어로 따로 맞춰야 한다.
- 표준 프레임을 고칠 때 송신기를 바꾸지 않아도 된다. 녹화 송신기는 결함 주입에만 집중한다.

### 2. 패킷은 직접 만든 바이너리(joint stream)로 한다

리틀 엔디언 고정 레이아웃에 매직(`VLJS`)과 버전 바이트를 붙인다. 뼈대 패킷과 프레임 패킷 두 종류다. 프레임 패킷에는 소스 ID, 시퀀스, t0(마이크로초), 루트 위치, 관절별 쿼터니언(float32 4개)과 신뢰도(1바이트)가 들어간다. 바이트 배치는 [ARCHITECTURE.md](../ARCHITECTURE.md) "UDP 패킷"에 둔다.

이유는 다음과 같다.

- 주제가 "입력이 나빠져도 무대를 지킨다"라서 관절별 신뢰도와 송신 기기 시계의 t0이 프레임마다 꼭 필요하다. VMC에는 관절별 신뢰도가 없다. 추적 상태는 V2.7의 `/VMC/Ext/OK`에 전체 단위 값 하나(OK=1, Bad=0)만 있고, V2.7은 대표 송신 앱(Virtual Motion Capture)에 아직 구현되지 않았다고 사양에 적혀 있다. 시각은 `/VMC/Ext/T (float){time}`가 있지만 송신 측의 상대 시각이고 단위가 정해져 있지 않으며 주로 통신 확인용이다. 그래서 프레임마다 t0로 지연을 재기에는 정의와 정밀도가 모자란다. 둘을 채우려면 확장 주소를 따로 만들어야 하고, 그러면 VMC 호환이라는 장점이 사라진다.
- 시퀀스 번호가 있어야 끊김, 순서 뒤바뀜, 손실을 셀 수 있다. M2의 결함 주입과 비교 표가 이 값에 기댄다. VMC에는 프레임 번호가 없고 송신 주기도 정해져 있지 않다.
- 30관절 프레임이 약 560바이트(소스 ID 12바이트 기준)로 MTU 하나에 들어간다. VMC는 뼈마다 OSC 메시지(주소 문자열 포함, 하나에 약 80바이트)를 보내서, 같은 내용이 여러 패킷(사양상 번들 하나는 1500바이트 이내)에 걸쳐 수 KB가 된다. 30뼈면 약 2.4KB, `HumanBodyBones` 전체면 약 4.4KB다.
- 받는 쪽이 할당 없이 파싱하고 깨진 패킷을 예외 없이 버린다(불변식 5). EditMode 테스트로 왕복과 깨진 입력을 확인했다.

## 버린 대안과 이유

### 1-B. 송신기가 표준 형식으로 바꿔 보낸다

장점은 Unity 쪽이 소스와 상관없는 수신기 하나로 끝나고, 웹캠 추적기처럼 Python에서 만드는 입력은 Unity 코드 없이 붙는다는 것이다. 버린 이유는 다음과 같다. Xsens MVN 어댑터는 이 방식으로 만들 수 없어 결국 두 가지 길이 생긴다. 좌표계와 기준 자세 변환을 Python에서 하면 Unity의 리타기팅 규약과 어긋나도 Unity 테스트로 잡을 수 없다. 표준 프레임을 고칠 때마다 송신기도 고쳐야 한다. 나중에 Python 입력을 위해 표준 형식 수신 어댑터가 필요해지면 그것도 어댑터 파일 하나로 더할 수 있으니 지금 정할 필요가 없다.

### 2-B. VMC 프로토콜(OSC over UDP)

장점은 VMC를 쓰는 기존 도구와 바로 이어지고 OSC 디버깅 도구를 쓸 수 있다는 것이다. 버린 이유는 위 "결정 2"에 적었다. 관절별 신뢰도와 시퀀스가 없고 시각은 지연 측정에 쓰기 어려우며 한 프레임이 여러 패킷에 걸치고, 송신기가 휴머노이드로 매핑해야 해서 1-B를 끌고 온다. VMC 입력이 필요해지면 `IMotionSource` 어댑터 하나로 더하면 되고, 그것이 불변식 1의 또 다른 증명이 된다.

### 메시지 직렬화 라이브러리(Protocol Buffers, FlatBuffers 등)

필드가 적고 고정이라 직접 만든 레이아웃이 더 작고 읽기 쉽다. 코드 생성 도구와 Unity 패키지를 늘릴 이유가 없다.

## 결과

- `VirtualLive.Input` 어셈블리에 표준 프레임(`MotionFrame`), `IMotionSource`, joint stream 코덱(`VirtualLive.Input.Wire.JointStreamCodec`)이 있다.
- #4 송신기는 ARCHITECTURE.md "UDP 패킷"의 레이아웃대로 뼈대 패킷을 1초마다, 프레임 패킷을 매 프레임 보낸다.
- #5 어댑터는 코덱으로 패킷을 읽고 BVH 관절 이름 매핑, 좌표계 변환, 기준 자세 정규화를 한 파일 안에서 한다.
- 레이아웃을 바꾸면 버전 바이트를 올린다. 받는 쪽은 버전이 다른 패킷을 버린다.
- VMC 입출력 어댑터는 승인 때 사용자가 더한 일로 #37에서 한다. joint stream을 대신하지 않고 따로 붙는다.
- 나중에 대체 ADR로 1-B나 2-B로 바꾸더라도 `MotionFrame`과 `IMotionSource`는 그대로 쓴다. 둘은 `Wire`를 참조하지 않는다. 바뀌는 것은 다음과 같다.
  - 코드: `Assets/VirtualLive/Input/Wire/JointStreamCodec.cs`, `Wire/JointStreamPackets.cs`, `Assets/Tests/EditMode/JointStreamCodecTests.cs`
  - 문서: ARCHITECTURE.md의 "UDP 패킷" 절과 "경계" 표의 입력 행, 이 ADR의 "결과"
  - 1-B를 고르면 #5의 완료 기준("매핑표와 좌표계 변환이 어댑터 안에 있다")이 맞지 않게 된다. 이슈 완료 기준의 변경이라 따로 `decision`이 필요하다. #4 송신기의 일도 매핑과 좌표계 변환만큼 커진다.
  - 2-B를 고르면 `BoneConfidence`는 상수로 채워지고 `Sequence`는 비게 된다. M2의 손실·순서 측정은 다른 방법으로 해야 한다.
