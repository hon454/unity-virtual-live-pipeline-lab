# 반다이남코 연구소 모션 데이터셋 춤 클립

송신기가 보내는 주 데이터다. 원본 파일을 고치지 않고 그대로 넣었다.

## 출처와 라이선스

- 데이터: [Bandai-Namco-Research-Motiondataset](https://github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset)의 `Bandai-Namco-Research-Motiondataset-1`
- 저작권: © 2022 Bandai Namco Research Inc.
- 라이선스: [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). 원문은 같은 폴더의 [LICENSE](LICENSE)다(원본 저장소의 파일 그대로).
- 비상업 포트폴리오에만 쓴다. 시연 영상과 저장소 README에 위 출처와 라이선스를 적는다.

라이선스는 2026-12-16에 확인했다. 원본 저장소 README의 "License" 절과 데이터셋 폴더의 `LICENSE`가 모두 CC BY-NC 4.0이다. 이 `LICENSE`는 2023-07-04 커밋 `6c813c5`에서 CC BY-NC-ND 4.0에서 CC BY-NC 4.0으로 바뀌었고, 아래 고정 커밋은 그 뒤다.

## 받은 방법

원본 저장소(약 300 MB)를 클론하지 않고, 고정한 커밋에서 파일 세 개만 받았다.

- 커밋: `74ead3ba1ae4696404e6086233779f60de8bf9ef` (2023-07-04, 받은 날의 기본 브랜치 HEAD)
- 주소: `https://raw.githubusercontent.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset/<커밋>/dataset/Bandai-Namco-Research-Motiondataset-1/<원본 경로>`

| 파일 | 원본 경로 | 크기(바이트) | SHA-256 |
| --- | --- | --- | --- |
| `dataset-1_dance-long_normal_001.bvh` | `data/dataset-1_dance-long_normal_001.bvh` | 5,800,141 | `991763028b881f3a40fd603a26a2524cd14712524f6287a298920ccf3248c990` |
| `dataset-1_dance-short_normal_001.bvh` | `data/dataset-1_dance-short_normal_001.bvh` | 2,381,120 | `a9bef1cd697e4274bc1e773c2eb30f9b2c525f1fd57deaf788a6f63ce87fa63f` |
| `LICENSE` | `LICENSE` | 19,346 | `3711f963c05d0be80d53e5923308a6dee31b203da23435c9cfb7c7b6e4dd5e19` |

다시 받거나 커밋된 파일이 원본과 같은지 확인하려면 [Tools/fetch_bandai_clips.py](../../Tools/fetch_bandai_clips.py)를 돌린다.

```bash
python3 Tools/fetch_bandai_clips.py --check
```

## 클립

길이는 BVH 헤더의 `Frames`와 `Frame Time`(0.0333333초)으로 계산했다. 데이터셋 README가 밝힌 프레임 레이트는 30 fps다.

| 클립 | 프레임 수 | Frame Time(초) | 프레임 레이트 | 길이(초) |
| --- | --- | --- | --- | --- |
| `dataset-1_dance-long_normal_001.bvh` | 4,751 | 0.0333333 | 30 fps | 158.37 |
| `dataset-1_dance-short_normal_001.bvh` | 1,901 | 0.0333333 | 30 fps | 63.37 |

두 클립 모두 MOTION 절의 데이터 줄 수가 `Frames`와 같다.

## 뼈

두 클립의 계층은 같다. 뼈 22개이고 모든 뼈가 채널 6개(`Xposition Yposition Zposition Zrotation Xrotation Yrotation`)를 가진다. 회전 순서는 Z, X, Y다. 오프셋 단위는 센티미터로 보인다(`Hips`가 바닥에서 약 93).

```text
joint_Root
└─ Hips
   ├─ Spine
   │  └─ Chest
   │     ├─ Neck
   │     │  └─ Head
   │     ├─ Shoulder_L
   │     │  └─ UpperArm_L
   │     │     └─ LowerArm_L
   │     │        └─ Hand_L
   │     └─ Shoulder_R
   │        └─ UpperArm_R
   │           └─ LowerArm_R
   │              └─ Hand_R
   ├─ UpperLeg_L
   │  └─ LowerLeg_L
   │     └─ Foot_L
   │        └─ Toes_L
   └─ UpperLeg_R
      └─ LowerLeg_R
         └─ Foot_R
            └─ Toes_R
```

`Head`, `Hand_L`, `Hand_R`, `Toes_L`, `Toes_R` 끝에 `End Site`가 있다. 손가락 뼈는 없다. Unity Humanoid 뼈와 잇는 매핑표는 송신기나 어댑터에 둔다([Docs/Assets.md](../../Docs/Assets.md) "모션캡처 데이터").
