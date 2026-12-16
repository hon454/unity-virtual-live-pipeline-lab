# 쓰는 법

## 문서

- 한국어 한다체로 쓴다. 표의 칸은 명사형으로 끝내도 된다.
- 엔진과 라이브러리 이름은 원문 그대로 쓴다(Humanoid, LateUpdate, Fusion).
- `~`는 `\~`로 쓴다. GFM은 한 문단에 `~`가 둘이면 취소선으로 그린다. 코드 스팬 안은 그대로 쓴다.
- 각 정보는 한곳에만 쓴다. 다른 문서에 있는 내용은 링크한다. 진행 상황을 모으는 파일을 만들지 않는다.
- 수치에는 조건과 실행 라벨을 붙인다([measurement.md](measurement.md)).
- 공개 저장소다. 특정 회사나 IP 이름을 쓰지 않는다. 데이터와 에셋의 출처 표시는 예외다.
- 선택지를 낼 때는 추천안을 먼저 밝히고, 이유를 이 프로젝트의 사실에 기대어 한두 문장으로 쓴다.

## README

독자는 이 프로젝트를 평가하는 사람이다. README는 그 자체로 완결된 문서이고, 지금 되는 것만 적는다.

- 마일스톤, 구현 계획, 앞으로 할 일을 적지 않고 [ROADMAP](../ROADMAP.md)을 링크하지 않는다. 계획은 ROADMAP과 이슈에 있다.
- 첫 화면은 지금 하는 일을 한 문단으로 소개하고, 최신 시연 영상(GitHub 첨부로 바로 재생, 안 되면 GIF. [DevLog](../DevLog/README.md) "이미지와 영상")과 "되는 것" 몇 줄을 둔다.
- 구조도는 만든 것을 실선, 만들지 않은 것을 회색 점선으로 그리고 범례 한 줄을 둔다. 무언가를 만들면 그 PR에서 실선으로 바꾼다.
- "잰 것"에는 측정한 결과만 조건과 함께 둔다. 잴 계획이나 에디터 한 순간의 값은 넣지 않는다.
- "잰 것"은 항목마다 소제목을 두고 **결과**, **조건**, **재현**을 목록으로 적는다. 조건이 길어 표 칸에 넣으면 읽기 어렵다.
- "개발 로그" 절은 첫 글과 함께 생긴다([DevLog](../DevLog/README.md) "목록").
- 절 순서: 소개와 시연, 되는 것, 직접 돌려 보기, 개발 로그(글이 생긴 뒤), 구조, 잰 것, 범위, 출처와 라이선스, 환경, 더 읽을 거리.

## 커밋 메시지

- [Conventional Commits](https://www.conventionalcommits.org/)다: `type(scope): summary`. summary는 소문자로 시작하는 영어 명령형이다.
- type: `feat`, `fix`, `refactor`, `test`, `docs`, `build`, `chore`, `perf`, `style`. `style`은 시각 다듬기([ADR-0002](../Decisions/0002-visual-quality-budget.md), [ADR-0003](../Decisions/0003-character-quality-milestone.md))에 쓴다.
- 제목만으로 이유가 분명하지 않으면 빈 줄 뒤에 영어 본문을 붙인다: 바꾼 이유, 달라진 동작, 근거가 된 실행 라벨.
- 이슈와 PR 제목도 같은 형식이다. squash merge한 커밋 제목이 PR 제목이 된다.

## scope

| scope | 영역 |
| --- | --- |
| `input` | 입력 어댑터, 표준 데이터 형식, `IMotionSource` |
| `cleanup` | 실시간 클린업(가림, 끊김, 떨림) |
| `retarget` | Humanoid 리타기팅, 아바타별 보정 |
| `ik` | IK 보정 |
| `stage` | 무대, 아바타 배치, 카메라 |
| `avatar` | 아바타 불러오기, 머티리얼과 셰이더(MToon 등) |
| `output` | 송출(Syphon), 지연 표시 |
| `network` | Photon 역할 세션, 포즈 패킷 |
| `console` | 운영자 콘솔 |
| `tools` | `Tools/`의 송신기, 추적기, 받는 스크립트 |
| `packages` | Unity 패키지, SDK |
| `docs` | 문서 |

scope가 둘 이상이면 주된 하나만 쓴다. 목록에 없는 영역이 생기면 이 표에 더하는 것도 같은 PR에서 한다.
