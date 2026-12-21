# AGENTS.md

녹화 모캡을 실시간 스트림처럼 흘려 체형이 다른 VRM 아바타 두 명에 입히고 송출하는 Unity 6.7 제작 툴이다. 질문은 "입력이 나빠져도 무대 화면을 어떻게 지키는가"다. 이 파일은 길을 안내만 한다. 규칙과 절차는 아래 문서에 있다.

## 세션을 시작하면

자기 세션의 유형을 확인하고 [workflow.md](Docs/Guides/workflow.md)의 해당 절을 따른다.

| 세션 | 하는 일 | 볼 절 |
| --- | --- | --- |
| 조정 | 이슈를 고르고 구현·검증 세션을 시작하고, PR을 합치고, 진행판을 갱신한다 | "조정 세션" |
| 구현 | 이슈 하나를 브랜치에서 구현하고 PR을 연다 | "구현 세션" |
| 검증 | PR 하나를 읽기만 하며 완료 기준별로 판정한다(Opus) | "검증 세션" |
| 마일스톤 검토 | 마일스톤 전체의 구조와 완료 기준을 검토한다(Fable) | "마일스톤 마무리" |

## 문서 지도

| 알고 싶은 것 | 볼 곳 |
| --- | --- |
| 할 일, 진행 중인 일, 막힌 일 | GitHub 이슈, PR, 마일스톤 |
| 마일스톤 목표와 완료 기준 | [Docs/ROADMAP.md](Docs/ROADMAP.md) |
| 지금의 구조, 데이터 흐름, 지켜야 할 불변식 | [Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md) |
| 이슈·브랜치·커밋·PR·세션 운영, 멈추는 조건 | [Docs/Guides/workflow.md](Docs/Guides/workflow.md) |
| Unity를 다루는 법 | [Docs/Guides/unity.md](Docs/Guides/unity.md) |
| 도구·패키지 버전, 호환 결과, 명령 | [Docs/Environment.md](Docs/Environment.md) |
| 에셋과 라이선스, 저장소에 넣는지 | [Docs/Assets.md](Docs/Assets.md) |
| 확정된 결정과 이유 | [Docs/Decisions/](Docs/Decisions/README.md) |
| 측정 규약 | [Docs/Guides/measurement.md](Docs/Guides/measurement.md) |
| README에 실은 측정값의 조건과 재현 방법 | [Docs/Measurements.md](Docs/Measurements.md) |
| 포트폴리오용 기록 이미지와 영상 | [Docs/Evidence/](Docs/Evidence/README.md) |
| 마일스톤별 개발 로그와 쓰는 법 | [Docs/DevLog/](Docs/DevLog/README.md) |
| 문서, 커밋, 이슈를 쓰는 법 | [Docs/Guides/writing.md](Docs/Guides/writing.md) |

## 어기면 되돌릴 수 없는 규칙

- 비밀 정보(Photon App ID 등)를 커밋하지 않는다. `PhotonAppSettings.asset`은 `.gitignore`에 있다.
- 재배포 조건이 분명하지 않은 파일(Photon SDK, 받는 아바타 샘플)을 커밋하지 않는다. [Docs/Assets.md](Docs/Assets.md)의 "저장소" 칸을 따른다.
- main에 직접 푸시하거나 force-push하지 않는다. main은 PR의 squash merge로만 바뀐다.
- 확정된 결정을 다시 열지 않는다. 근거가 사실과 다를 때만 [Docs/Decisions/](Docs/Decisions/README.md)의 절차를 따른다.
- 사람의 결정이 필요한 일([workflow.md](Docs/Guides/workflow.md) "멈추는 조건")은 스스로 정하지 않는다.
- 공개 저장소다. 특정 회사나 IP 이름을 파일, 커밋, 이슈, PR에 쓰지 않는다.
