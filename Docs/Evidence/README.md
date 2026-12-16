# 기록

이 프로젝트가 발전해 온 순간을 이미지, GIF, 영상으로 남긴다. 나중에 포트폴리오와 블로그에 쓰려는 자료다. PR을 설명하려고 만드는 것이 아니다. PR에서 링크할 수는 있다.

## 남기는 것

- **처음 된 순간:** 두 아바타가 처음 같은 안무를 춘 장면처럼
- **아직 안 되던 때와 된 뒤:** 기법을 넣기 전과 후. 실패한 상태도 의도적으로 남긴다
- **측정 결과:** 비교 표를 그린 차트
- **마일스톤 시연 영상**

일상적인 화면 확인용 스크린샷은 남기지 않는다.

## 규칙

- 폴더는 `Docs/Evidence/YYYY-MM-DD-주제/`이고, 파일은 Git LFS로 들어간다.
- 크기: PNG는 폭 1280px, 한 장 1 MB 이하. GIF는 폭 960px, 10초 이내, 5 MB 이하. 넘으면 해상도나 길이를 줄이고, 더 긴 장면은 아래 영상 규칙을 따른다.
- 영상은 마일스톤 시연까지 모두 유튜브에 일부 공개로 올리고, 대표 프레임 PNG만 저장소에 넣는다. 연대표의 주제 칸은 그 PNG에 영상 링크를 건다. 올리는 절차는 [개발 로그](../DevLog/README.md) "이미지와 영상"에 있다.
- 화면은 Unity 안에서 고정 카메라로 렌더링해 남긴다. 사용자의 화면을 녹화하지 않는다. 예외로, 송출이 OBS까지 가는 것을 보이는 OBS 창과 Unity 창 캡처는 남긴다. 개인 정보가 보이지 않게 두 창만 찍는다. OBS로 찍는 시연 영상은 사람이 OBS 장면을 잡는다.
- 남긴 것마다 아래 연대표에 한 줄을 더한다. 촬영 조건(입력 데이터와 구간, 설정, 실행 라벨)을 적는다.
- 그런 순간을 만든 구현 세션이 남긴다. 마일스톤 검토가 빠진 순간을 찾고, 포트폴리오 후보에 ★를 붙인다.

## 연대표

| 날짜 | 주제 | 보여 주는 것 | 조건 | 관련 | 후보 |
| --- | --- | --- | --- | --- | --- |
| 2026-12-16 | [아바타 후보 라인업](2026-12-16-avatar-candidates/lineup.png) | 받은 후보 11명을 UniVRM 0.131.5로 불러와 T자세로 나란히 세운 첫 화면. VRM 0.x도 MToon10으로 렌더링된다 | `AvatarComparisonTests`, 고정 정사영 카메라, 1280×720, 디렉셔널 라이트 하나. Seed-san 크레딧: VRM 사양 저장소 샘플. 로그인이 필요한 4명은 #35에서 더했다 | #6, #35 | |
| 2026-12-16 | [무대 기준선](2026-12-16-stage-baseline/wide.png) | 코드로 만든 무대에 두 아바타(VRM1_Constraint_Twist_Sample, Seed-san 0.85배)를 세운 첫 화면. 3점 조명과 림 라이트, 그림자, 톤매핑·블룸·색 보정, MToon 외곽선이 들어간 ADR-0002 기준선이다. 아직 T자세다 | `StageTests.Stage_RendersFixedCameraPng`, `Wide` 구도, 1280×720. Seed-san © VirtualCast, Inc.(VRM Public License 1.0) | #8 | |
| 2026-12-16 | [두 아바타의 첫 안무](2026-12-16-first-dance/two-avatars.gif) | 녹화 안무를 Humanoid 리타기팅으로 체형이 다른 두 아바타(왼쪽 VRM1_Constraint_Twist_Sample, 오른쪽 Seed-san 0.85배)에 같은 프레임에 입힌 첫 장면. 두 아바타가 같은 동작을 춘다 | 짧은 클립(`dataset-1_dance-short_normal_001.bvh`) 360\~538프레임을 2프레임마다(15 fps, 6초) 루프백 UDP로 재생. `RetargetTests.Evidence_FirstDance_RendersWideShotFrames`, `Wide` 구도, 960×540, 프레임마다 자세를 확정한 뒤 렌더(실시간 아님). GIF: `ffmpeg -framerate 15 -i Logs/retarget-evidence/frames/f_%03d.png -vf "split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle" -loop 0 two-avatars.gif`, 2.1 MB. 모션 © 2022 Bandai Namco Research Inc.(CC BY-NC 4.0), Seed-san © VirtualCast, Inc.(VRM Public License 1.0) | #9 | ★ |
| 2026-12-16 | [Syphon 송출과 지연 표시](2026-12-16-syphon-output/stage-with-latency.png) | 무대 카메라를 Syphon으로 보낸 첫 화면. `syphon-received.png`는 같은 프로세스의 Syphon 클라이언트가 받은 그림(1920×1080을 1280으로 줄임, 지연 표시 없음)이고, `stage-with-latency.png`는 Unity 화면처럼 무대 위 오른쪽 구석에 t1→t4 지연(최근 2초 평균·최대, UI Toolkit, Noto Sans KR)을 얹은 그림이다 | 짧은 클립(`dataset-1_dance-short_normal_001.bvh`) 64프레임 고정값(`retarget_short_clip.bytes`)을 루프백 UDP로 30 fps 반복. `StageOutputTests.Syphon_ClientReceivesStageCamera_WhileRecordedClipPlays`, `StageOutputTests.Evidence_LatencyOverlay_RendersOverStageCamera`, `Wide` 구도. batch 모드 에디터 테스트라 카메라와 UI 패널을 테스트가 직접 그렸고 화면의 지연 값(약 4 ms)은 측정값이 아니다. 모션 © 2022 Bandai Namco Research Inc.(CC BY-NC 4.0), Seed-san © VirtualCast, Inc.(VRM Public License 1.0) | #10 | |
| 2026-12-16 | [M1 다듬기 전후](2026-12-16-m1-polish/after-wide.png) | 시연 녹화 직전 다듬기(ADR-0002)의 전후. `before-*.png`는 #8 기준선 값, `after-*.png`는 #26에서 조명, 톤매핑·블룸·색 보정, 카메라 구도, 지연 표시 색을 바꾼 값이다. 구도(`wide`, `twoshot`, `lowangle`)마다 같은 프레임이다. `before-latency.png`와 `after-latency.png`는 지연 표시 상자를 비교한다 | 구도 PNG: 커밋한 고정값 녹화(`retarget_short_clip.bytes`)의 21번째 프레임(시퀀스 600)으로 자세를 고정하고 `RetargetTests.Evidence_Polish_RendersEachShotOnFixedFrame`이 1920×1080으로 그린 뒤 1280으로 줄였다. 지연 PNG: `StageOutputTests.Evidence_LatencyOverlay_RendersOverStageCamera`, `Wide` 구도, 1280×720, 실시간 재생이라 자세와 값은 전후가 다르다. Seed-san 로봇 팔 케이블은 실행마다 조금 다르다. 모션 © 2022 Bandai Namco Research Inc.(CC BY-NC 4.0), Seed-san © VirtualCast, Inc.(VRM Public License 1.0) | #26 | ★ |
| 2026-12-16 | [![M1 시연](2026-12-16-m1-demo/thumb.png)](https://youtu.be/Tr0TjjZMtlA) | M1 시연 30초. 녹화 안무가 실시간 스트림처럼 들어와 체형이 다른 두 아바타(왼쪽 VRM1_Constraint_Twist_Sample, 오른쪽 Seed-san 0.85배)에 같은 프레임에 입혀지고, 무대 카메라가 Syphon으로 OBS에 나간다. 유튜브 일부 공개 | `python3 Tools/run_demo.py`(짧은 클립 `dataset-1_dance-short_normal_001.bvh` 루프백 UDP 실시간 재생, #26 다듬기 값), Game 뷰 1920×1080. OBS 33.0.3 Syphon 클라이언트(`VirtualLive Stage`) 소스를 녹화한 62초 중 5\~35초를 잘랐다(H.264 1920×1080 60 fps, 소리 없음). 지연 표시는 Unity 화면에만 있어 영상에는 없다. 대표 프레임은 17초 지점이다. 자르기: `ffmpeg -ss 5 -i <OBS 녹화.mov> -t 30 -c:v libx264 -crf 18 -preset slow -pix_fmt yuv420p -an -movflags +faststart m1-demo-30s.mp4`. `obs-unity.png`는 같은 데모를 다시 띄워 OBS 창(위, Syphon 클라이언트 소스)과 Unity 창(아래, Game 뷰 오른쪽 위 t1→t4 지연 평균·최대)을 `screencapture -x -o -l <창 id>`로 따로 찍고 폭 1280으로 줄여 세로로 붙였다: `ffmpeg -i obs.png -i unity.png -filter_complex "[0]scale=1280:-2:flags=lanczos[a];[1]scale=1280:-2:flags=lanczos[b];[a][b]vstack" obs-unity.png`. 두 창은 찍은 순간이 달라 자세가 다르다. 모션 © 2022 Bandai Namco Research Inc.(CC BY-NC 4.0), Seed-san © VirtualCast, Inc.(VRM Public License 1.0), VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc.(VRM Public License 1.0). 같은 크레딧을 영상 설명에 적었다 | #11 | ★ |
| 2026-12-16 | [바퀴 경계의 루트 이어 붙이기](2026-12-16-loop-root/after.gif) | 짧은 클립이 한 바퀴 돌아 처음으로 돌아가는 순간(송신 시작 63.37초) 앞뒤 2초. `before.gif`(main 송신기)는 두 아바타가 무대 앞쪽에서 1.7 m 뒤로 순간 이동하고, `after.gif`(#63 송신기)는 같은 자리에서 이어진다. `after-190s.gif`는 같은 실행의 세 번째 경계(190.1초)다. 클립 첫 프레임이 뒤를 보고 있어 몸의 방향은 경계에서 바뀐다 | `python3 Tools/run_demo.py --batchmode --duration 200 --port 39611`(짧은 클립 `dataset-1_dance-short_normal_001.bvh` 루프백 UDP 실시간 재생, 전은 `--duration 72`). 무대의 입력 포트를 촬영 동안만 39611로 바꿨다(같은 맥의 다른 에디터가 39600을 쓰고 있어서, 커밋하지 않음). 경계 4.5초 전에 `unity command script eval`로 에디터 업데이트마다 `StageCamera`를 960×540 렌더 텍스처에 그려 담는 레코더를 7초 걸고(30 fps), 송신 시작 기준 경계 ±1초의 60장 중 한 장 걸러 15 fps GIF로 만들었다: `ffmpeg -framerate 15 -i s_%03d.png -vf "split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle" -loop 0`. 400 KB, 575 KB, 566 KB. 모션 © 2022 Bandai Namco Research Inc.(CC BY-NC 4.0), Seed-san © VirtualCast, Inc.(VRM Public License 1.0), VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc.(VRM Public License 1.0) | #63 | |
