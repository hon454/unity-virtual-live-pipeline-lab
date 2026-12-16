# Unity 버추얼 라이브 파이프라인 실험실

녹화 모캡으로 클린업부터 송출까지, 입력이 나빠져도 무대 화면을 지키는 Unity 제작 툴이다. Unity 6.7 LTS로 만든다.

녹화된 댄스 모션캡처 데이터를 실시간 스트림처럼 흘려보내고, 체형이 다른 VRM 아바타 두 명이 같은 안무를 춘다. 모션은 매 프레임 클린업, Humanoid 리타기팅, 아바타별 보정과 IK를 거쳐 OBS로 송출된다. 모션 오퍼레이터와 카메라 디렉터는 다른 클라이언트에서 Photon으로 같은 장면에 접속한다(맥 한 대에서도 Photon 클라우드를 거친다). 모션캡처 장비 없이 녹화 데이터와 맥북으로 만든다. 장비가 생기면 입력 어댑터 하나만 더하도록 입력 계층을 나눈다.

이 프로젝트가 답할 질문은 하나다.

> 입력이 나빠져도(가림, 떨림, 끊김, 네트워크 흔들림) 무대 화면을 어떻게 지키는가?

## 상태

Unity 6.7 URP 프로젝트와 송출·아바타 패키지의 호환 확인까지 했다. 계획은 [Docs/ROADMAP.md](Docs/ROADMAP.md), 구조는 [Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md), 작업 방식은 [AGENTS.md](AGENTS.md)에 있다. 개발 과정은 [Docs/Evidence/](Docs/Evidence/README.md)에 남긴다.

## 직접 돌려 보기

```bash
python3 Tools/run_demo.py
```

BVH 송신기를 백그라운드로 켜고, 이 프로젝트를 연 Unity 에디터(없으면 새로 연다)에서 데모 장면을 열어 Play 모드로 들어간다. Ctrl+C로 끝내면 송신기와 Play 모드도 함께 멈춘다. Photon SDK나 아바타 파일이 없으면 준비 명령을 알려 주고 멈춘다. 옵션은 `--help`에 있다.

## 개발 로그

마일스톤마다 무엇을 만들었고, 왜 그렇게 했고, 어디서 막혔는지를 한 편씩 쓴다. 목록과 쓰는 법은 [Docs/DevLog/](Docs/DevLog/README.md)에 있다.

| 마일스톤 | 한 줄 | 글 |
| --- | --- | --- |
| M1 | 두 아바타가 녹화 안무를 추고 송출된다 | 마무리 때 쓴다 |

## 구조

```mermaid
flowchart LR
    subgraph Sources["입력 (별도 프로세스)"]
        Rec["녹화 모캡 송신기<br/>BVH · 결함 주입"]
        Xs["Xsens MVN 형식 송신기"]
        Cam["웹캠 추적기<br/>얼굴 · 상체"]
    end
    subgraph Unity["Unity 제작 툴"]
        Ad["입력 어댑터"] --> Std["표준 데이터<br/>휴머노이드 본 + ARKit 52<br/>시각 · 신뢰도"]
        Std --> Clean["실시간 클린업<br/>Update"]
        Clean --> Ret["Humanoid 리타기팅<br/>아바타별 보정"]
        Ret --> IK["IK 보정<br/>LateUpdate"]
        IK --> Stage["무대<br/>VRM 아바타 2명 · 카메라"]
        Stage --> Out["송출<br/>Syphon 또는 NDI"]
        Console["운영자 콘솔"] --- Stage
        Net["Photon 역할 세션<br/>모션 오퍼레이터 · 카메라 디렉터"] --- Stage
    end
    Rec -- UDP --> Ad
    Xs -- UDP --> Ad
    Cam -- UDP --> Ad
    Out --> OBS["OBS"]
```

- **입력:** 녹화된 댄스 모캡(BVH)을 실시간처럼 보내는 송신기가 주 입력이다. 송신기는 관절 가림, 떨림, 끊김을 일부러 넣을 수 있다. Xsens MVN의 공개 스트리밍 형식을 흉내 내는 송신기로 "새 장비 = 어댑터 1개"를 보인다. 웹캠은 얼굴 표정과 상체만 받는 보조 입력이다.
- **표준 데이터:** 모든 입력은 휴머노이드 본 회전과 ARKit 이름의 블렌드셰이프 52개로 바뀐다. 프레임마다 소스 시각, 수신 시각, 신뢰도를 싣는다.
- **처리 순서:** 클린업과 리타기팅은 Update에서, IK 보정은 LateUpdate에서 한다. 소품과 카메라까지 같은 프레임 안에 끝낸다.
- **역할 세션:** 모션 오퍼레이터는 입력 소스를 바꾸고 결함을 확인한다. 카메라 디렉터는 카메라 컷을 바꾼다. 포즈 패킷은 직접 설계한다.

## 측정할 것

- 결함 종류와 필터 설정별 떨림과 지연
- 아바타별 보정(발 고정 또는 손 관통) 전후 비교
- 입력에서 송출 화면까지의 지연
- 역할 세션의 포즈 패킷 크기와 원격 화면 지연

## 만들지 않는 것

포즈 인식 모델 학습, 무대 모델링과 유료 에셋(조명, 포스트 프로세싱, 카메라 구도에만 시간을 정해 투자한다), 웹캠 전신 추적, 기능만 많은 UI.

## 출처와 라이선스

이 저장소와 시연에 쓰는 남의 데이터와 에셋이다. 전체 목록과 저장소에 넣는지 여부는 [Docs/Assets.md](Docs/Assets.md)에 있다.

- **모션 데이터:** [Bandai-Namco-Research-Motiondataset](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) © 2022 Bandai Namco Research Inc., [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). 춤 클립 두 개를 그대로 넣었고, 리타기팅 테스트 고정값은 그 파생물이다. 비상업 포트폴리오에만 쓴다. 자세한 출처는 [MotionData/BandaiNamco/](MotionData/BandaiNamco/README.md)에 있다.
- **아바타:** Seed-san © VirtualCast, Inc. — [VRM Public License 1.0](https://vrm.dev/licenses/1.0/), VRM 사양 저장소 샘플. VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc. — VRM Public License 1.0, VRM 사양 저장소 샘플. 둘 다 저장소에 넣지 않고 `Tools/fetch_avatars.py`로 받는다.
- **글꼴:** Noto Sans KR, [SIL Open Font License 1.1](Assets/VirtualLive/UI/Resources/VirtualLiveUI/Fonts/OFL.txt).

## 환경

- macOS, Apple Silicon
- Unity 6.7 LTS
- Python(송신기와 웹캠 추적기)
- OBS Studio
- Photon Fusion 2 SDK는 저장소에 없다. Photon에서 받아 `Tools/import_photon_fusion.sh`로 넣는다.
