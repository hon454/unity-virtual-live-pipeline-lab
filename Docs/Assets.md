# 데이터와 에셋

쓰는 데이터와 에셋, 각각의 라이선스와 저장소에 넣는지 여부다. 시연 영상과 README에는 여기 있는 모든 출처를 적는다.

## 아바타

체형이 다른 VRM 아바타 2명을 무대에 세운다. 널리 쓰이는 무료 샘플로 시작한다.

| 아바타 | 쓰임 | 라이선스 | 저장소 |
| --- | --- | --- | --- |
| [Seed-san](https://github.com/vrm-c/vrm-specification/tree/master/samples/Seed-san) | 첫 호환 확인(통과, 머리에서 발까지 1.256 m), 무대 후보 | VRM Public License 1.0(세부 조건은 파일 메타 정보) | 넣지 않음. `Tools/fetch_avatars.py`로 받음 |
| VRoid AvatarSample A·B·C 중 하나 | 무대 후보 | [VRoid 샘플 모델 이용 조건](https://vroid.pixiv.help/hc/en-us/articles/4402614652569-Do-VRoid-Studio-s-sample-models-come-with-conditions-of-use) | 넣지 않음 |
| 니코니코 입체짱(Alicia Solid) | 무대 후보 | 공식 페이지의 규약 원문 | 넣지 않음 |
| [100Avatars](https://github.com/gfodor/100avatars) | 극단적인 비율의 시험용. 시연 영상에는 쓰지 않음 | 저장소의 라이선스 | 넣지 않음 |
| VRoid Studio로 직접 만든 아바타(필요할 때) | 키가 작고 머리 비율이 큰 체형 | 직접 제작(VRoid 기본 자산) | `.vrm`, `.vroid`를 Git LFS로 넣음 |

- 받지 않은 샘플은 `Tools/`의 스크립트로 받아 `Assets/Avatars/Downloaded/`에 둔다. 이 폴더는 `.gitignore`에 있다.
- 무대의 두 명은 키, 팔다리 길이, 머리 비율을 비교해 체형 차이가 큰 조합을 사용자에게 추천하고 사용자가 고른다. 체형 차이가 클수록 발 미끄러짐과 손 관통이 드러나 2주 차 보정 비교에 좋다.
- 샘플끼리 체형 차이가 작으면 사용자가 VRoid Studio로 아바타 하나를 만들어 보탠다.
- 시연 영상을 공개하기 전에 쓴 모델마다 영상 공개 허용, 크레딧 표기, 상업 이용 조건을 확인하고 이 문서에 적는다.
- BOOTH 등의 판매 아바타와 VRoid Hub의 다른 사람 모델은 쓰지 않는다.

## 모션캡처 데이터

| 데이터 | 쓰임 | 라이선스 | 저장소 |
| --- | --- | --- | --- |
| [반다이남코 연구소 모션 데이터셋](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) 첫 번째 데이터셋(17종 동작 × 15 스타일)의 BVH | 주 데이터. 춤 클립을 송신기로 보낸다 | CC BY-NC 4.0(2026-12-16 확인) | `dance-long`, `dance-short`의 `normal` 클립만 [MotionData/BandaiNamco/](../MotionData/BandaiNamco/README.md)에 넣었다. 출처, 라이선스, 원본 커밋, 길이는 그 README에 있다. `Tools/fetch_bandai_clips.py`로 다시 받거나 확인한다 |
| [CMU 모션캡처 데이터베이스](https://mocap.cs.cmu.edu/resources.php)의 cgspeed BVH 변환본 | 보조 데이터. 거친 데이터라 클린업 시연 재료 | 변환자가 용도 제한 없음, 출처 표시 요청 | 넣지 않음. 받는 스크립트만 둔다 |
| Mixamo 대기 애니메이션 | 입력이 끊겼을 때 넘어갈 대기 자세 | 상업 이용 가능, 원본 재배포 금지 | 넣지 않음. 사용자가 받는다(Adobe 로그인) |

- 반다이남코 데이터는 노이즈 제거와 비율 정리를 거쳤다. 춤 클립은 약 158초와 63초라 30초 시연은 한 클립의 구간을 잘라 쓸 수 있다.
- CMU 데이터의 [4TU FBX 변환본](https://data.4tu.nl/datasets/0448aab2-3332-449f-a8e2-d208cb58c7df)은 CC BY-NC 4.0이라 cgspeed 변환본과 섞지 않는다.
- 쓰지 않는 것: Motorica Dance Dataset(연구용, 재배포와 상업 이용 금지), AIST++(SMPL 형식, 원본 영상과 SMPL 라이선스가 따로 있음).
- 데이터셋마다 BVH 뼈 이름이 다르다. 데이터셋별로 BVH 뼈와 Unity Humanoid 뼈를 잇는 매핑표를 송신기나 어댑터에 둔다.
- 모션 데이터 폴더 이름을 `Recordings/`로 하지 않는다. Unity.gitignore의 `/[Rr]ecordings/` 규칙 때문에 커밋되지 않는다.

## 그 밖의 에셋

- **음악:** 저작권 문제가 없는 무료 음원(YouTube 오디오 보관함 등). 사용자가 고른다. 데이터셋의 동작이 음악과 맞춰져 있지 않으므로 박자를 정확히 맞추지 않는다. 상업 음원은 쓰지 않는다.
- **셰이더:** UniVRM에 들어 있는 MToon.
- **카메라:** Cinemachine(`com.unity.cinemachine`, 프로젝트에 이미 있다)으로 카메라 여러 대와 컷 전환을 만든다.
- **무대:** Unity 기본 바닥과 조명. 에셋 스토어에서 사는 것은 없다.
- **콘솔 UI 폰트:** 한글을 쓰면 Noto Sans KR(SIL OFL).
- **Python:** BVH 읽기(직접 구현하거나 작은 라이브러리), MediaPipe, VMC를 쓰면 python-osc.

## 확인할 것

- CMU 원본 사이트의 이용 조건 원문
- 샘플 아바타 중 VRM 0.x 파일(VRoid AvatarSample, 입체짱)이 Unity 6.7의 UniVRM에서 1.0으로 바뀌어 문제없이 열리는지. VRM 1.0인 Seed-san은 확인했다
- VRoid AvatarSample과 니코니코 입체짱의 정확한 이용 조건
