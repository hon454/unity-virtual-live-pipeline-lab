# 쓰는 법

## 문서

- 한국어 한다체로 쓴다. 표의 칸은 명사형으로 끝내도 된다.
- 엔진과 라이브러리 이름은 원문 그대로 쓴다(Humanoid, LateUpdate, Fusion).
- `~`는 `\~`로 쓴다. GFM은 한 문단에 `~`가 둘이면 취소선으로 그린다. 코드 스팬 안은 그대로 쓴다.
- 각 정보는 한곳에만 쓴다. 다른 문서에 있는 내용은 링크한다. 진행 상황을 모으는 파일을 만들지 않는다.
- 수치에는 조건과 실행 라벨을 붙인다([measurement.md](measurement.md)).
- 공개 저장소다. 특정 회사나 IP 이름을 쓰지 않는다. 데이터와 에셋의 출처 표시는 예외다.
- 선택지를 낼 때는 추천안을 먼저 밝히고, 이유를 이 프로젝트의 사실에 기대어 한두 문장으로 쓴다.

## 커밋 메시지

- [Conventional Commits](https://www.conventionalcommits.org/)다: `type(scope): summary`. summary는 소문자로 시작하는 영어 명령형이다.
- type: `feat`, `fix`, `refactor`, `test`, `docs`, `build`, `chore`, `perf`.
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
| `output` | 송출(Syphon), 지연 표시 |
| `network` | Photon 역할 세션, 포즈 패킷 |
| `console` | 운영자 콘솔 |
| `tools` | `Tools/`의 송신기, 추적기, 받는 스크립트 |
| `packages` | Unity 패키지, SDK |
| `docs` | 문서 |

scope가 둘 이상이면 주된 하나만 쓴다. 목록에 없는 영역이 생기면 이 표에 더하는 것도 같은 PR에서 한다.
