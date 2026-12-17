# 데이터와 에셋

쓰는 데이터와 에셋, 각각의 라이선스와 저장소에 넣는지 여부다. 시연 영상과 README에는 시연과 저장소에 쓰는 것의 출처를 적는다.

## 아바타

체형이 다른 VRM 아바타 2명을 무대에 세운다. 널리 쓰이는 무료 샘플로 시작한다.

후보의 체형과 시각 항목 비교는 [Avatars/comparison.md](Avatars/comparison.md)에 있다. 이용 조건은 2026-12-16에 각 배포처 원문과 파일 메타 정보에서 확인했다.

| 아바타 | 쓰임 | 배포처 | 받기 | 영상 공개 | 크레딧 | 상업 이용 | 저장소 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Seed-san | UniVRM 불러오기 스모크 테스트. M1 무대(#7 첫 결정, 루트 균일 스케일 0.85) | [VRM 사양 저장소 샘플](https://github.com/vrm-c/vrm-specification/tree/master/samples/Seed-san) | 받음 | 가능. [VRM Public License 1.0](https://vrm.dev/licenses/1.0/), 메타 `avatarPermission: everyone` | 필요(메타 `creditNotation: required`) | 가능, 법인 포함(메타 `commercialUsage: corporation`) | 넣지 않음. `Tools/fetch_avatars.py`로 받음 |
| VRM1_Constraint_Twist_Sample | M1 무대(#7 첫 결정) | [VRM 사양 저장소 샘플](https://github.com/vrm-c/vrm-specification/tree/master/samples/VRM1_Constraint_Twist_Sample) | 받음 | 가능. VRM Public License 1.0, 메타 `avatarPermission: everyone` | 필요 없음(메타 `creditNotation: unnecessary`) | 가능, 법인 포함(메타 `commercialUsage: corporation`) | 넣지 않음. `Tools/fetch_avatars.py`로 받음 |
| VRoid AvatarSample A·B·C | 무대는 A와 C(#7 결정, 2026-12-16 다시 엶). B는 후보 | [VRoid Hub](https://hub.vroid.com/characters/2843975675147313744/models/5644550979324015604)(A. B·C 주소는 `Tools/fetch_avatars.py`), VRoid Studio 앱의 프리셋 | 받음. pixiv 로그인과 VRoid Hub 약관 동의가 필요해 사람이 받는다(#35) | 가능. [샘플 모델 이용 조건](https://vroid.pixiv.help/hc/ja/articles/4402394424089)(최종 갱신 2024-12-26)이 영리·비영리를 가리지 않고 상업 활동을 포함한 여러 용도를 허락하고, 촬영한 영상으로 작품을 만드는 것을 예로 든다 | 필요 없음(이용 조건, 메타 `credit=unnecessary`) | 가능, 법인 포함(메타 `corporate_commercial_use=allow`). CC0는 아니다 | 넣지 않음. 정당한 이유 없는 유료 재배포는 금지다. `Tools/fetch_avatars.py`에 받는 법과 SHA-256이 있다 |
| 니코니코 입체짱(Alicia Solid) | 무대 후보 | [공식 페이지](https://3d.nicovideo.jp/alicia/), [VRM 배포 페이지](https://3d.nicovideo.jp/works/td32797) | 받음. 니코니코 계정 로그인과 규약 동의가 필요해 사람이 받는다([규약](https://3d.nicovideo.jp/alicia/rule.html) 제1조 1항 (2), #35) | 가능. 영상 작품과 기술 데모에 쓸 수 있고 공중송신을 허락한다(규약 제3조 1항) | 필요 없음(공식 페이지 "표기 불필요". 콘텐츠 트리 등록은 노력 의무, 제3조 4항) | 개인과 단체는 가능, 법인은 대상이 아님(제1조 1항 (6)). 메타의 폭력·성적 표현은 `Disallow` | 넣지 않음. `Tools/fetch_avatars.py`에 받는 법과 SHA-256이 있다 |
| [100Avatars](https://github.com/PolygonalMind/100Avatars) Jimmy, Kate, Samuela, LilBro, BigBro | 극단적인 비율의 시험용, VRM 0.x 변환 확인. 시연 영상에는 쓰지 않음 | [제작자 저장소](https://github.com/PolygonalMind/100Avatars) | 받음 | 가능(README "any project", 메타 `allowedUserName: Everyone`) | 필요 없음(메타 `licenseName: CC0`) | 가능. 다만 크게 고치지 않고 그대로 파는 것은 금지(README) | 넣지 않음. `Tools/fetch_avatars.py`로 받음 |
| VRoid Studio로 직접 만든 아바타(필요할 때) | 키가 작고 머리 비율이 큰 체형 | 직접 제작(VRoid 기본 자산) | - | - | - | - | `.vrm`, `.vroid`를 Git LFS로 넣음 |

무대의 두 명은 #7에서 VRoid AvatarSample_A(1.558 m)와 AvatarSample_C(1.767 m)로 정했다(2026-12-16, 처음 결정을 다시 엶). 키가 21 cm 달라 스케일을 걸지 않는다. 두 파일은 VRM 0.x이고 불러올 때 1.0으로 바뀐다. 배치 값은 `Assets/VirtualLive/Stage/StageLayout.cs`에 있다. 파일이 없으면 무대는 받는 명령을 알리고 멈추고, 무대 테스트는 건너뛴다.

M1의 무대는 VRM1_Constraint_Twist_Sample과 Seed-san(루트 균일 스케일 0.85, 약 1.34 m 대 1.62 m)이었다. M1 기록 이미지와 시연 영상에는 이 둘이 나온다.

AvatarSample_A와 C는 크레딧이 필요 없지만(이용 조건, 메타 `credit=unnecessary`) 시연 영상, README, 기록 이미지에 출처를 함께 적는다. 값은 파일 메타의 `title`, `author`다.

> VRoid AvatarSample_A, AvatarSample_C — VRoid Project, VRoid 샘플 모델 이용 조건 (https://vroid.pixiv.help/hc/ja/articles/4402394424089)

M1 기록에 Seed-san이 나오면 아래 크레딧을 적는다(메타 `creditNotation: required`). 값은 파일 메타의 `name`, `copyrightInformation`, `licenseUrl`이다.

> Seed-san © VirtualCast, Inc. — VRM Public License 1.0 (https://vrm.dev/licenses/1.0/), VRM 사양 저장소 샘플

VRM1_Constraint_Twist_Sample은 크레딧이 필요 없지만(메타 `creditNotation: unnecessary`) 같은 자리에 출처를 함께 적는다.

> VRM1_Constraint_Twist_Sample (c) 2022 pixiv Inc. — VRM Public License 1.0, VRM 사양 저장소 샘플

- VRoid 샘플 모델 이용 조건의 예전 도움말 주소(`vroid.pixiv.help/hc/en-us/articles/4402614652569`)는 404다. 지금 원문은 위 표의 `4402394424089` 글이고, VRoid Hub의 각 모델 페이지도 이 글을 가리킨다(2026-12-16 확인). 같은 글은 샘플로 만든 VRM의 재배포·개변 범위를 CC0로 설정하는 것을 금지한다.
- VRoid AvatarSample과 입체짱은 배포처 로그인이 필요해 스크립트로 받지 않는다. 사람이 받아 `Tools/fetch_avatars.py`의 `MANUAL`에 적힌 이름으로 `Assets/Avatars/Downloaded/`에 두면, 스크립트가 SHA-256을 확인한다.
- VRM Public License 1.0은 세부 조건을 파일의 "라이선스 설정"(메타 정보)에 맡긴다(제1조 8항, 제2조 1항). 그래서 위 칸은 메타 값을 적었다.

- 받지 않은 샘플은 `Tools/`의 스크립트로 받아 `Assets/Avatars/Downloaded/`에 둔다. 이 폴더는 `.gitignore`에 있다.
- 무대의 두 명은 키, 팔다리 길이, 머리 비율을 비교해 체형 차이가 큰 조합을 사용자에게 추천하고 사용자가 고른다. 체형 차이가 클수록 발 미끄러짐과 손 관통이 드러나 M2 보정 비교에 좋다.
- 샘플끼리 체형 차이가 작으면 사용자가 VRoid Studio로 아바타 하나를 만들어 보탠다.
- 시연 영상을 공개하기 전에 쓴 모델마다 영상 공개 허용, 크레딧 표기, 상업 이용 조건을 확인하고 이 문서에 적는다.
- BOOTH 등의 판매 아바타와 VRoid Hub의 다른 사람 모델은 쓰지 않는다.

## 모션캡처 데이터

| 데이터 | 쓰임 | 라이선스 | 저장소 |
| --- | --- | --- | --- |
| [반다이남코 연구소 모션 데이터셋](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) 첫 번째 데이터셋(17종 동작 × 15 스타일)의 BVH | 주 데이터. 춤 클립을 송신기로 보낸다 | CC BY-NC 4.0(2026-12-16 확인) | `dance-long`, `dance-short`의 `normal` 클립만 [MotionData/BandaiNamco/](../MotionData/BandaiNamco/README.md)에 넣었다. 출처, 라이선스, 원본 커밋, 길이는 그 README에 있다. `Tools/fetch_bandai_clips.py`로 다시 받거나 확인한다 |
| [CMU 모션캡처 데이터베이스](https://mocap.cs.cmu.edu/resources.php)의 cgspeed BVH 변환본 | 보조 데이터. 거친 데이터라 클린업 시연 재료 | 변환자가 용도 제한 없음, 출처 표시 요청 | 넣지 않음. 받는 스크립트만 둔다 |
| Mixamo 대기 애니메이션 | 입력이 끊겼을 때 넘어갈 대기 자세 | 상업 이용 가능, 원본 재배포 금지 | 넣지 않음. 사용자가 받는다(Adobe 로그인) |

- 리타기팅 테스트 고정값 `Assets/Tests/PlayMode/Fixtures/retarget_short_clip.bytes`와 `retarget_short_clip_directions.txt`는 위 `dance-short` `normal` 클립(CC BY-NC 4.0)의 64프레임(1초마다)을 바꾼 파생물이다. 같은 출처와 라이선스를 따르고, [MotionData/BandaiNamco/](../MotionData/BandaiNamco/README.md)의 출처 표기가 이 파일에도 적용된다. `Tools/make_retarget_recording.py`로 다시 만든다.
- EditMode 테스트 고정값 `Assets/Tests/EditMode/Fixtures/joint_stream_v1_skeleton.bytes`와 `joint_stream_v1_frame.bytes`도 같은 `dance-short` `normal` 클립(CC BY-NC 4.0)의 뼈대와 한 프레임(120번)을 패킷으로 바꾼 파생물이다. 같은 출처와 라이선스를 따르고, `Tools/make_joint_stream_fixture.py`로 다시 만든다.
- EditMode 테스트 고정값 `Assets/Tests/EditMode/Fixtures/mvn_cross_skeleton.bytes`, `mvn_cross_frame.bytes`, `mvn_cross_datagram.bytes`도 같은 `dance-short` `normal` 클립(CC BY-NC 4.0)의 뼈대와 한 프레임(120번)을 joint stream 패킷과 MVN 데이터그램으로 바꾼 파생물이다. 같은 출처와 라이선스를 따르고, `Tools/make_mvn_fixture.py`로 다시 만든다.
- EditMode 테스트 고정값 `Assets/Tests/EditMode/Fixtures/vmc_cross_skeleton.bytes`, `vmc_cross_frame.bytes`, `vmc_cross_bundle_0.bytes`, `vmc_cross_bundle_1.bytes`도 같은 `dance-short` `normal` 클립(CC BY-NC 4.0)의 뼈대와 한 프레임(120번)을 joint stream 패킷과 VMC 데이터그램(OSC 번들 두 개)으로 바꾼 파생물이다. 같은 출처와 라이선스를 따르고, `Tools/make_vmc_fixture.py`로 다시 만든다.
- 반다이남코 데이터는 노이즈 제거와 비율 정리를 거쳤다. 춤 클립은 약 158초와 63초라 30초 시연은 한 클립의 구간을 잘라 쓸 수 있다.
- CMU 데이터의 [4TU FBX 변환본](https://data.4tu.nl/datasets/0448aab2-3332-449f-a8e2-d208cb58c7df)은 CC BY-NC 4.0이라 cgspeed 변환본과 섞지 않는다.
- 쓰지 않는 것: Motorica Dance Dataset(연구용, 재배포와 상업 이용 금지), AIST++(SMPL 형식, 원본 영상과 SMPL 라이선스가 따로 있음).
- 데이터셋마다 BVH 뼈 이름이 다르다. 데이터셋별로 BVH 뼈와 Unity Humanoid 뼈를 잇는 매핑표를 입력 어댑터에 둔다([ADR-0001](Decisions/0001-motion-input-wire-format.md)).
- 모션 데이터 폴더 이름을 `Recordings/`로 하지 않는다. Unity.gitignore의 `/[Rr]ecordings/` 규칙 때문에 커밋되지 않는다.

## 웹캠 추적기 모델

`Tools/webcam_tracker.py`(#166)가 쓰는 MediaPipe Tasks 모델 묶음(`.task`)이다. 2026-12-17에 공식 주소에서 받아 크기, 배포 서버가 알리는 MD5, SHA-256을 확인했다.

| 모델 | 쓰임 | 배포처 | 라이선스 | 저장소 |
| --- | --- | --- | --- | --- |
| Face Landmarker `face_landmarker.task`(float16, 버전 1, 3,758,596바이트, SHA-256 `64184e229b263107bc2b804c6625db1341ff2bb731874b0bcc2fe6544e0bc9ff`) | 얼굴 블렌드셰이프 52개와 얼굴 변환 행렬 | [공식 모델 저장소](https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task), [안내](https://ai.google.dev/edge/mediapipe/solutions/vision/face_landmarker) | 모델 카드는 Apache 2.0을 적는다. 묶음 전체(메타데이터 포함)에 그 라이선스가 걸리는지는 공개 질문에 답이 없다([포럼](https://discuss.ai.google.dev/t/mediapipe-face-landmarker-license-coverage-and-third-party-hosting-clarification/197824)) | 넣지 않음. `Tools/fetch_webcam_models.py`로 받음 |
| Pose Landmarker full `pose_landmarker_full.task`(float16, 버전 1, 9,398,198바이트, SHA-256 `5134a3aad27a58b93da0088d431f366da362b44e3ccfbe3462b3827a839011b1`) | 몸 점 33개의 세계 좌표와 visibility·presence | [공식 모델 저장소](https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task), [안내](https://ai.google.dev/edge/mediapipe/solutions/vision/pose_landmarker) | 위와 같다 | 넣지 않음. `Tools/fetch_webcam_models.py`로 받음 |

- 저장소에 넣지 않는 이유: 묶음 전체의 재배포 조건이 분명하지 않다(위 포럼 질문). 공식 주소에서 누구나 받을 수 있으므로 받는 스크립트로 충분하다. 받은 파일은 `Tools/webcam/models/`에 두고 이 폴더는 `.gitignore`에 있다.
- 받는 스크립트는 버전 붙은 경로(`…/float16/1/…`)에서 받고, `MODELS`에 고정한 SHA-256으로 확인한다. 크기와 MD5도 함께 본다. 하나라도 틀리면 받은 파일을 지우고 실패한다. 배포처가 같은 경로의 파일을 바꾸면 받기가 실패하므로, 그때 새 파일의 출처와 해시를 다시 확인하고 고친다.
- Pose Landmarker는 lite·full·heavy가 있다. 상체 정확도와 CPU 지연 사이에서 full을 골랐다. 이 맥의 추론 시간은 이슈 #167에서 잰다.

## 그 밖의 에셋

- **음악:** 저작권 문제가 없는 무료 음원(YouTube 오디오 보관함 등). 사용자가 고른다. 데이터셋의 동작이 음악과 맞춰져 있지 않으므로 박자를 정확히 맞추지 않는다. 상업 음원은 쓰지 않는다.
- **셰이더:** Unity Toon Shader 0.16.1-preview(`com.unity.toonshader`, `Toon/Toon`). 라이선스는 Unity Companion License([LICENSE.md](https://github.com/Unity-Technologies/com.unity.toonshader/blob/master/LICENSE.md))이고 Unity를 쓰는 프로젝트에서 쓸 수 있다. 저장소에 넣지 않고 `Packages/manifest.json`의 레지스트리 버전으로 받는다. 패키지 샘플(캐릭터 에셋은 라이선스가 따로 있다)은 가져오지 않는다. 아바타의 MToon 값은 불러올 때 이 셰이더로 옮긴다(#131). UniVRM에 들어 있는 MToon10은 UniVRM 기본 경로로 불러온 아바타에 그대로 쓰인다. 고른 과정은 [Avatars/toon-shaders.md](Avatars/toon-shaders.md)에 있다.
- **카메라:** Cinemachine 3.1.8(`com.unity.cinemachine`)로 구도마다 카메라 한 대를 두고 컷으로 전환한다.
- **무대:** Unity 기본 도형(바닥, 원형 단, 배경 벽, 빛 막대)과 조명, URP 포스트 프로세싱을 코드로 만든다([ADR-0002](Decisions/0002-visual-quality-budget.md)). 에셋 스토어에서 사는 것은 없다.
- **운영자 화면 폰트:** Noto Sans KR Regular, Bold(`NotoSansKR-Regular.otf`, `NotoSansKR-Bold.otf`). [notofonts/noto-cjk](https://github.com/notofonts/noto-cjk) 저장소 커밋 `f8d1575`의 `Sans/SubsetOTF/KR/`에서 받았다(2026-12-16). 라이선스는 SIL Open Font License 1.1이고, 글꼴만 따로 팔지 않으면 재배포와 상업 이용을 허락한다. 저장소에 넣었다(Git LFS): `Assets/VirtualLive/UI/Resources/VirtualLiveUI/Fonts/`, 라이선스 원문은 같은 폴더의 `OFL.txt`. SHA-256은 Regular `69975a0ac8472717870aefeab0a4d52739308d90856b9955313b2ad5e0148d68`, Bold `5a6ceb287ed2fc6cfc6213144ebea68cbd94b20fc9eb873d8486493bf02d9bda`. 지연 표시(#10)와 M2 운영자 콘솔이 쓴다.
- **Python:** BVH 읽기는 직접 구현했다(`Tools/bvh_reader.py`). 웹캠 추적기는 MediaPipe 1.4.0(Apache 2.0, [PyPI](https://pypi.org/project/mediapipe/))과 OpenCV를 추적기 전용 가상 환경에 깐다(`Tools/webcam/requirements.txt`, 이슈 #21 결정 5 "가"). 패키지는 저장소에 넣지 않는다. 나머지 `Tools/`는 표준 라이브러리만 쓴다. VMC 송신기의 OSC는 직접 구현했다(`Tools/vmc_osc.py`).

## 확인할 것

- CMU 원본 사이트의 이용 조건 원문
