# 실제 VMC 도구와 주고받기 (#161)

VMC를 쓰는 기존 도구 하나와 무대가 두 방향으로 동작을 주고받은 기록이다. 저장소에는 도구 이름을 쓰지 않고 "VMC Performer/Marionette 역할의 도구"로만 적는다. 사람이 맥 한 대에서 돌렸다(2026-12-18). 확인 순서는 [vmc-tool-check.md](../../Guides/vmc-tool-check.md)다.

## 그림: 무대 → 도구

[stage-vs-tool.png](stage-vs-tool.png)는 위아래 두 쌍이고, 각 쌍의 왼쪽이 무대 Game 뷰, 오른쪽이 VMC Marionette 역할 도구의 아바타다. 무대가 보낸 녹화 춤을 도구의 아바타가 같은 팔, 같은 쪽으로 따라 춘다. 위는 한 팔을 머리 위로 들고 다른 팔을 옆으로 뻗은 순간, 아래는 두 팔을 비스듬히 내린 순간이다.

- 무대: `python3 Tools/run_demo.py --input bvh --vmc-out --duration 60`. 녹화 춤을 받아 `VmcMotionOutput`이 127.0.0.1:39540으로 보냈다. 터미널의 `VMC 출력 상태`는 frames 82, datagrams 164, largest 1448 bytes, send errors 0, self loop False였다.
- 도구: VMC 받기 켬, 포트 39540, UDP, 몸 자세 전신, 얼굴 끔, 보내기 끔.
- 찍은 법: 두 창을 같은 순간에 macOS 창 캡처로 찍었다. 도구 쪽은 툴바, 정보 칸, 얼굴 추적 칸을 잘라 아바타만 남겼다. 두 쌍을 이어 붙인 1400×1080을 폭 1280으로 줄였다.
- 오른쪽 아바타는 도구에 기본으로 든 모델이다. 사람이 이 그림을 그대로 올리기로 정했다([PR #239의 결정 코멘트](https://github.com/hon454/unity-virtual-live-pipeline-lab/pull/239#issuecomment-7841041908), 2026-12-18).

## 기록: 도구 → 무대

`vmc-tool-20261218-210123.jsonl`, `vmc-tool-20261218-210540.jsonl`은 VMC Performer 역할 도구(웹캠 추적)가 보낸 것을 `Tools/vmc_tool_log.py --forward 127.0.0.1:39541`이 1초마다 요약해 쓴 기록이다. 길이는 `-210123`이 214.8초, `-210540`이 1380.3초다. 안내 대본은 각 90초(21:02, 21:06 시작)였고 기록 스크립트를 그보다 길게 켜 두었다. 둘째 기록에는 아바타끼리 비교한 실행(21:26 시작한 같은 대본, 확인 결과 2)도 들어 있다. 무대는 `run_demo.py --input vmc --external --port 39541 --guide Tools/demo_scripts/vmc-tool-check.json`으로 받았다. 기록에는 주소, 형식 태그, 뼈 이름, 회전 값만 있다. 도구 화면에 사람 얼굴 추적이 보여 이 방향의 화면은 남기지 않았다.

| 칸 | 값 |
| --- | --- |
| 데이터그램 | 초당 약 300개, 20\~4468 B, invalid 0 |
| 프레임 | 초당 약 64, 간격 평균 15 ms, 프레임당 55뼈(손가락, 눈, 턱 포함) |
| `/VMC/Ext/T` | 보내지 않는다. 그래도 무대가 대본 90초 동안 끊김 없이 받았다 |
| `Root/Pos` | `"root"`, 원점, identity(w −1) |
| 그 밖 주소 | `Blend/Val`, `Blend/Apply`, `Cam`, `OK` |

## 결과

- 받기: 맞다. `T`가 없어도 프레임 경계가 맞게 나뉘었다.
- 회전 축과 좌우: 두 방향 모두 맞다. 사람 대신 도구 아바타와 무대 아바타를 나란히 놓고 봤을 때 드는 팔, 팔 방향(위, 옆, 앞), 고개가 같았다(거울 아님). VMC 어댑터의 회전 가정(Unity 좌표계의 정규화 로컬 회전, T자세 identity)이 이 도구에서 맞다.
- 기준 자세: 어긋났다. 도구가 Hips 위치를 0.51 m 높이로 보내 무대 아바타의 무릎이 굽었다. #238로 나눴고, 고쳤다, PR #268. 다리를 정확히 identity로 보내면 VMC 어댑터가 다리와 엉덩이 위치를 추적하지 않음으로 표시하고, 클린업이 대기 자세의 다리와 원점의 선 높이(0.92 m)를 넣는다(ADR-0005). 같은 입력을 넣은 무대의 된 뒤 그림은 [2026-12-21-vmc-tool-hips/after.png](../2026-12-21-vmc-tool-hips/after.png)다.
- 무대 → 도구: 녹화 춤으로 확인했다. 그래서 T자세와 팔 들기 단계는 없고, 춤 안의 팔 들기와 옆으로 뻗기가 두 화면에서 같았다.

근거는 이슈 #161의 [확인 결과 1](https://github.com/hon454/unity-virtual-live-pipeline-lab/issues/161#issuecomment-7839982991), [2](https://github.com/hon454/unity-virtual-live-pipeline-lab/issues/161#issuecomment-7840361355), [3](https://github.com/hon454/unity-virtual-live-pipeline-lab/issues/161#issuecomment-7840538884)이다.
