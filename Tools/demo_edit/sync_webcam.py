"""웹캠 원본의 어느 시점이 무대 웹캠 장면에 들어갔는지 찾는다(이슈 #256). edit_demo.py가 부른다.

추적기는 데모가 시작할 때 원본을 처음부터 되풀이해 읽기 시작하므로(--webcam-video, --loop) 웹캠 장면이 원본의
어디서 시작했는지 정해지지 않는다. 원본과 녹화의 무대 송출 칸에서 팔 높이(어깨 대비 손목 높이, 양팔 평균)를 0.1초
간격으로 재고, 원본을 한 바퀴 돌리며 상관이 가장 큰 어긋남을 고른다. 웹캠 가상 환경으로 돈다.
"""

from pathlib import Path

STEP = 0.1
HEAD = 1.5  # 입력 전환 직후 섞이는 동안은 빼고 잰다
TAIL = 0.5
STAGE_CROP = (640, 0, 640, 720)  # 무대 송출 칸 왼쪽 절반(왼쪽 아바타만, 두 아바타가 섞이지 않게)


def arm(lm):
    """어깨 대비 손목 높이(양팔 평균). 클수록 팔을 든 것."""
    return ((lm[11].y - lm[15].y) + (lm[12].y - lm[16].y)) / 2


def best_offset(a, b, min_valid=30):
    """b를 원본 신호 a의 어느 어긋남 k(a[k:]가 b와 겹침, 끝에서 처음으로 돈다)에 맞출 때 상관이 가장 큰지.
    돌려주는 값 (상관, k). 맞출 수 없으면 None."""
    import numpy as np
    n = len(a)
    best = None
    for k in range(n):
        x = a[(np.arange(len(b)) + k) % n]
        m = np.isfinite(x) & np.isfinite(b)
        if m.sum() < min_valid:
            continue
        c = np.corrcoef(x[m], b[m])[0, 1]
        if best is None or c > best[0]:
            best = (c, k)
    return best


def find_start(source, take, models, span_video):
    """span_video: 녹화(take)에서 웹캠 장면의 (시작, 끝) 초. 돌려주는 값 (장면 시작에 들어간 원본 시각, 상관)."""
    import cv2
    import mediapipe as mp
    import numpy as np
    from mediapipe.tasks.python import BaseOptions, vision

    pose = vision.PoseLandmarker.create_from_options(vision.PoseLandmarkerOptions(
        base_options=BaseOptions(model_asset_path=str(Path(models) / "pose_landmarker_full.task")), num_poses=2))

    def series(path, t0, t1, crop=None):
        cap = cv2.VideoCapture(str(path))
        out = []
        t = t0
        while t < t1:
            cap.set(cv2.CAP_PROP_POS_MSEC, t * 1000)
            ok, bgr = cap.read()
            if not ok:
                break
            if crop:
                x, y, w, h = crop
                bgr = bgr[y:y + h, x:x + w]
            r = pose.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB)))
            vals = [arm(lm) for lm in r.pose_landmarks]
            out.append(np.mean(vals) if vals else np.nan)
            t += STEP
        return np.array(out)

    cap = cv2.VideoCapture(str(source))
    length = cap.get(cv2.CAP_PROP_FRAME_COUNT) / cap.get(cv2.CAP_PROP_FPS)
    a = series(source, 0, length)
    b = series(take, span_video[0] + HEAD, span_video[1] - TAIL, crop=STAGE_CROP)
    found = best_offset(a, b)
    if found is None:
        raise RuntimeError("웹캠 원본과 녹화에서 팔을 충분히 찾지 못해 시점을 맞출 수 없다")
    c, k = found
    return (k * STEP - HEAD) % length, c
