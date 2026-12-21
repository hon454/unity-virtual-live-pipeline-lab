# 측정 결과

[README](../README.md) "측정 결과"에 실은 값의 조건과 재현 방법이다. 구간과 용어의 정의는 [measurement.md](Guides/measurement.md)에 있다.

## 새 입력을 붙이는 데 든 변경

| 입력 | 전송 | 담는 칸 | 어댑터 | 붙일 때 더한 것 |
| --- | --- | --- | --- | --- |
| 녹화(BVH) | UDP joint stream, 39600 | 몸(뼈 회전, 엉덩이 위치), 신뢰도(가린 관절만 0) | [`BvhUdpMotionSource.cs`](../Assets/VirtualLive/Input/Bvh/BvhUdpMotionSource.cs) | 첫 입력(기준, PR #43) |
| MVN 형식 | UDP MVN 실시간 스트림, 9763 | 몸, 신뢰도(빠진 분절 0) | [`MvnUdpMotionSource.cs`](../Assets/VirtualLive/Input/Mvn/MvnUdpMotionSource.cs) | 어댑터만(PR #156) |
| VMC | OSC 1.0 over UDP, 39539 | 몸, 신뢰도(0.1초 안에 받은 뼈 1). 정확히 identity로 오는 다리는 추적하지 않음 | [`VmcUdpMotionSource.cs`](../Assets/VirtualLive/Input/Vmc/VmcUdpMotionSource.cs) | 어댑터만(PR #164) |
| 웹캠 | UDP webcam stream 버전 2, 39700 | 상체, 얼굴(블렌드셰이프 52개, 머리 회전, 시선), 신뢰도. 팔의 화면 안 방향은 몸 점의 이미지 좌표로, 깊이는 세계 좌표로 잡음. 다리, 엉덩이, 화면 밖 팔은 추적하지 않음 | [`WebcamUdpMotionSource.cs`](../Assets/VirtualLive/Input/Webcam/WebcamUdpMotionSource.cs) | 어댑터만(PR #175. 표준 프레임은 얼굴 칸 주석만 +4 −3줄) |

- **결과:** 녹화 다음의 세 입력은 어댑터를 붙인 PR에서 공통 코드(주석 제외)를 바꾸지 않았다. 공통 코드는 그 앞뒤에 바뀌었다. MVN 형식을 붙이기 직전에 BVH 어댑터의 UDP 수신 코드를 공통 파일(`UdpFrameReceiver.cs`)로 떼어 냈다(PR #148). 세 입력을 붙인 뒤에는 표준 프레임의 얼굴 칸을 두 아바타의 표정으로 옮기는 무대 코드(PR #177)를 더했다. 웹캠 얼굴은 이때부터 화면에 나온다. 결과를 다듬으면서 어느 입력에나 같이 걸리는 규칙 넷도 더했다: 신뢰도 문턱(PR #179), 아바타 어깨 너비에 맞춘 손 위치(PR #232), 입력 전환 섞기(PR #190, 1초로 늘린 것은 PR #235), 추적하지 않는 뼈([ADR-0005](Decisions/0005-untracked-bones.md), PR #268). 얼굴 코드와 규칙 넷 모두 입력 이름으로 갈리지 않는다.
- **조건:** "어댑터만"은 그 어댑터를 붙인 PR에서 표준 프레임, 공통 UDP 수신, 다른 어댑터, 클린업, 리타기팅, 무대 파일의 코드가 바뀌지 않았다는 뜻이다. 운영자 콘솔의 입력 목록에 등록하는 코드는 세지 않았다. 첫 입력인 녹화는 붙이는 비용을 견줄 앞선 입력이 없어 기준으로만 둔다.
- **재현:** `gh pr diff <PR 번호>`로 그 PR이 바꾼 파일과 줄을 본다. PR 번호는 표의 마지막 칸에 있다.

## 리타기팅 오차

- **결과:** 뼈 방향 오차 평균 2.2°, 최대 11.4°(AvatarSample_A의 엉덩이→목).
- **조건:** 짧은 춤 클립(`dataset-1_dance-short_normal_001.bvh`) 64프레임(1초마다), 무대의 두 아바타, 주요 뼈 9개(엉덩이→목, 위·아래팔, 허벅지, 정강이)의 방향을 BVH 원본 관절 위치로 계산한 방향과 비교했다. 표본 1152개, 손 위치 보정은 끄고 쟀다.
- **재현:** PlayMode 테스트 `RetargetTests.Retarget_RecordedClip_BothStageAvatarsFollowSourceBoneDirections`. 아바타를 바꾸기 전 값과 경위는 [M2 개발 로그](DevLog/M2.md) "잰 것"에 있다.

## 클린업 전후 비교

- **결과:** 끊김·가림에서 돌아온 뒤 0.5초 안의 최대 튐이 133.6°/프레임에서 29.7°로 줄었다(같은 틱 원본 39.6°). 떨림 RMS는 8308에서 3460 °/s²로 줄었다(원본 3239). 대신 필터 지연으로 원본과의 자세 오차 평균이 3.71°에서 8.01°로 늘었다. 클린업이 받은 프레임을 입히기까지 더하는 시간은 실시간 측정에서 보이지 않았다([지연 표](Evidence/2026-12-16-cleanup-compare/latency.md)).
- **조건:** 짧은 춤 클립 송신기 출력 26.7초(시퀀스 2450\~3249)에 시드 24의 끊김(1초)·왼팔 가림(1.5초)·떨림(RMS 3°, 2초)을 넣고, 클린업 끔과 메우기+One Euro filter 기본값(1 Hz, β 0.01)을 프레임 단위로 재생해 비교했다. 두 아바타의 주요 뼈 9개, 발 고정 끔.
- **재현:** `python3 Tools/compare_cleanup.py`, 실행 라벨 `78-cleanup-compare-1`. 결함과 설정마다의 [비교 표](Evidence/2026-12-16-cleanup-compare/results.md)와 차트는 [M2 개발 로그](DevLog/M2.md) "잰 것"에 있다.

## 원격 지연과 네트워크 영향

| 프리셋 | 건 흔들림(한 방향) | 원격 지연 평균(ms) | 최대(ms) | 멈춘 프레임 |
| --- | --- | ---: | ---: | ---: |
| none | 0 ms ±0 ms, 잃음 0% | 188.3 | 214.7 | 9 |
| lan | 20 ms ±5 ms, 잃음 0% | 187.4 | 217.6 | 0 |
| wifi | 50 ms ±20 ms, 잃음 1% | 219.1 | 239.7 | 15 |
| bad | 150 ms ±50 ms, 잃음 5% | 290.7 | 310.0 | 25 |

- **결과:** 흔들림이 없을 때 디렉터 화면은 오퍼레이터가 받은 프레임보다 평균 188.3 ms 늦다. bad에서는 290.7 ms로 늘고 입력이 멈춘 프레임이 약 29초에 25개다. 컷 지연(디렉터의 컷 → 오퍼레이터 송출 화면)은 흔들림 없이 평균 90.0 ms, 최대 96.3 ms다.
- **조건:** 2026-12-17, 맥 한 대(arm64, macOS 27.2.1)에서 에디터 Play가 오퍼레이터, 맥용 빌드가 디렉터로 Photon 클라우드의 Shared 세션 하나에 붙었다. 입력은 BVH 녹화다. 원격 지연은 오퍼레이터의 수신(t1)부터 디렉터 화면의 렌더 끝(t4)까지다. `Tools/net_impair.py`가 이 맥에서 나가는 Photon UDP에만 흔들림을 걸어 포즈는 한 번 흔들린다. 프리셋마다 약 30초, 재생 지연은 자동(66.7 ms)이다. 같은 맥이라 두 프로세스와 에디터의 부하가 섞인다.
- **재현:** `python3 Tools/run_demo.py --role-session --inputs bvh,vmc`로 두 클라이언트를 띄우고, 프리셋마다 `sudo python3 Tools/net_impair.py on <프리셋>`을 건 뒤(끝나면 `off`) `python3 Tools/net_check_table.py --label <실행 라벨>`로 표를 만든다. 실행 라벨 `m4-net-check-1`. 받음·늦음·잃음 열까지 담은 표와 조건은 [이슈 #189의 결과 댓글](https://github.com/hon454/unity-virtual-live-pipeline-lab/issues/189#issuecomment-7808720435)과 [M4 개발 로그](DevLog/M4.md) "잰 것"에 있다.
