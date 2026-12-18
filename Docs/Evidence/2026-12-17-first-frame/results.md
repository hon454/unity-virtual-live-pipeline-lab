# 첫 프레임 전후 수치 (#204)

[ARCHITECTURE.md](../../ARCHITECTURE.md) "무대"의 `StageLateUpdate`에서 옮긴 수치다.

`StageFirstFrameTests`는 원점에서 1.6 m 떨어진 첫 프레임 뒤 1초 동안 보정이 바꾼 엉덩이 높이가 1 cm 이하인지 발 고정을 켜고 끈 두 경우에 본다. 고치기 전 코드에서는 발 고정 켬 5.00 cm, 끔 0 cm였다. 발 고정이 불러온 T자세 발 자리에 디뎠다가 첫 프레임에 다리를 그 자리로 늘여 아바타가 떠 보였다.
