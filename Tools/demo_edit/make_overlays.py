"""시연 편집에 겹칠 그림과 웹캠 랜드마크 영상을 만든다(이슈 #256). edit_demo.py가 부른다.

만드는 것(출력 폴더에):
  static.png        네 칸 외곽선과 라벨(내내)
  cap-XX.png        장면 자막, 단계, 진행 막대(단계마다 하나). 순서는 timeline.segments와 같다
  playhead.png      진행 막대 위 현재 위치 표시
  webcam-frame.png  웹캠 칸 테두리와 라벨
  webcam-skel.mp4   웹캠 구간의 랜드마크 영상. 사람 영상은 읽자마자 버리고 선만 그린다

웹캠 가상 환경(Tools/webcam/.venv: Pillow, OpenCV, MediaPipe)으로 돈다. 칸 자리는 M5 OBS 장면(1920×1080:
왼쪽 운영자 콘솔, 오른쪽 위 무대 송출, 아래 가운데 디렉터 앱, 오른쪽 아래 역할 상자)에 맞췄다.
"""

from pathlib import Path

FONT = "/System/Library/Fonts/AppleSDGothicNeo.ttc"  # macOS. index 0 보통, 6 굵게
FW, FH = 1920, 1080
ACCENT = (110, 170, 255, 255)
BAR_X, BAR_Y, BAR_W = 660, 702, 1240
PLAYHEAD_Y = 690
PANES = [
    (130, 0, 380, 1080, "운영자 콘솔 · 에디터"),
    (640, 0, 1280, 720, "무대 송출 · 오퍼레이터가 내보내는 화면"),
    (640, 720, 640, 360, "디렉터 앱 · 다른 클라이언트(Photon 세션)"),
    (1280, 720, 640, 360, "오퍼레이터 역할 상자"),
]
PILL = {None: (60, 70, 100, 235), "before": (200, 110, 40, 240), "after": (40, 150, 90, 240)}
WEBCAM_W, WEBCAM_H = 384, 216
WEBCAM_X, WEBCAM_Y = 640 + 1280 - WEBCAM_W - 18, 48
WEBCAM_LABEL = "웹캠 추적 결과 · 랜드마크만(얼굴 영상 없음)"


def _font(size, bold=False, path=FONT):
    from PIL import ImageFont
    return ImageFont.truetype(path, size, index=6 if bold else 0)


def draw_static(out, font=FONT):
    from PIL import Image, ImageDraw
    im = Image.new("RGBA", (FW, FH), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    f = _font(20, True, font)
    for x, y, w, h, label in PANES:
        d.rectangle([x + 2, y + 2, x + w - 3, y + h - 3], outline=ACCENT, width=3)
        tw = d.textlength(label, font=f)
        d.rectangle([x + 2, y + 2, x + 2 + tw + 20, y + 34], fill=(20, 40, 90, 230))
        d.text((x + 12, y + 6), label, font=f, fill=(255, 255, 255, 255))
    im.save(Path(out) / "static.png")


def draw_captions(out, captions, length, font=FONT):
    """단계마다 cap-XX.png 하나. 돌려주는 값은 그린 장수."""
    from PIL import Image, ImageDraw
    n = 0
    total = len(captions)
    for cap in captions:
        for step in cap.steps:
            im = Image.new("RGBA", (FW, FH), (0, 0, 0, 0))
            d = ImageDraw.Draw(im)
            cx, cy = 660, 500
            d.rectangle([cx, cy, cx + 900, cy + 180], fill=(8, 10, 24, 205))
            d.text((cx + 18, cy + 12), f"장면 {cap.index + 1} / {total} · {cap.at}~{cap.end}초",
                   font=_font(22, False, font), fill=(140, 190, 255, 255))
            d.text((cx + 18, cy + 42), cap.title, font=_font(40, True, font), fill=(255, 255, 255, 255))
            d.text((cx + 18, cy + 96), cap.desc, font=_font(20, False, font), fill=(220, 225, 240, 255))
            pf = _font(20, True, font)
            pw = d.textlength(step.label, font=pf)
            d.rounded_rectangle([cx + 18, cy + 132, cx + 18 + pw + 28, cy + 166], radius=8, fill=PILL[step.kind])
            d.text((cx + 32, cy + 137), step.label, font=pf, fill=(255, 255, 255, 255))
            # 진행 막대: 지난 장면 파랑, 지금 장면 노랑, 남은 장면 회색
            d.rectangle([640, 688, 1920, 718], fill=(8, 10, 24, 220))
            for other in captions:
                x0, x1 = BAR_X + BAR_W * other.at / length, BAR_X + BAR_W * other.end / length
                if other.index < cap.index:
                    col = (110, 170, 255, 255)
                elif other.index == cap.index:
                    col = (255, 200, 90, 255)
                else:
                    col = (60, 66, 90, 255)
                d.rectangle([x0 + 1, BAR_Y - 8, x1 - 1, BAR_Y + 4], fill=col)
                d.text((x0 + 4, BAR_Y - 30), str(other.index + 1), font=_font(14, False, font),
                       fill=(200, 205, 225, 255))
            im.save(Path(out) / f"cap-{n:02d}.png")
            n += 1
    Image.new("RGBA", (6, 24), (255, 255, 255, 255)).save(Path(out) / "playhead.png")
    return n


def draw_webcam_frame(out, font=FONT):
    from PIL import Image, ImageDraw
    im = Image.new("RGBA", (FW, FH), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    x, y, w, h = WEBCAM_X, WEBCAM_Y, WEBCAM_W, WEBCAM_H
    d.rectangle([x - 2, y - 2, x + w + 1, y + h + 1], outline=(255, 255, 255, 255), width=2)
    d.rectangle([x - 2, y + h + 2, x + w + 1, y + h + 30], fill=(20, 40, 90, 255))
    d.text((x + 8, y + h + 5), WEBCAM_LABEL, font=_font(16, False, font), fill=(255, 255, 255, 255))
    im.save(Path(out) / "webcam-frame.png")


def render_webcam_skeleton(out, source, models, start, seconds, fps=30):
    """웹캠 원본의 start초부터 seconds초 동안 랜드마크만 그린 영상. 원본 끝에 닿으면 처음으로 돌아간다
    (추적기의 --loop와 같다). 사람 영상 픽셀은 출력에 들어가지 않는다."""
    import cv2
    import mediapipe as mp
    import numpy as np
    from mediapipe.tasks.python import BaseOptions, vision

    w, h = WEBCAM_W, WEBCAM_H
    opts = lambda name: BaseOptions(model_asset_path=str(Path(models) / name))  # noqa: E731
    pose = vision.PoseLandmarker.create_from_options(vision.PoseLandmarkerOptions(
        base_options=opts("pose_landmarker_full.task"), running_mode=vision.RunningMode.VIDEO))
    face = vision.FaceLandmarker.create_from_options(vision.FaceLandmarkerOptions(
        base_options=opts("face_landmarker.task"), running_mode=vision.RunningMode.VIDEO, num_faces=1))
    cap = cv2.VideoCapture(str(source))
    count = int(cap.get(cv2.CAP_PROP_FRAME_COUNT))
    writer = cv2.VideoWriter(str(Path(out) / "webcam-skel.mp4"), cv2.VideoWriter_fourcc(*"mp4v"), fps, (w, h))
    bones = [(11, 12), (11, 13), (13, 15), (12, 14), (14, 16), (11, 23), (12, 24), (23, 24)]
    conns = vision.FaceLandmarksConnections
    face_lines = ((conns.FACE_LANDMARKS_FACE_OVAL, (255, 200, 120)), (conns.FACE_LANDMARKS_LEFT_EYE, (255, 255, 255)),
                  (conns.FACE_LANDMARKS_RIGHT_EYE, (255, 255, 255)), (conns.FACE_LANDMARKS_LIPS, (200, 170, 255)))
    first = int(round(start * fps))
    for i in range(int(round(seconds * fps))):
        cap.set(cv2.CAP_PROP_POS_FRAMES, (first + i) % count)
        ok, bgr = cap.read()
        if not ok:
            raise RuntimeError(f"웹캠 원본의 {(first + i) % count}번째 프레임을 읽지 못했다")
        img = mp.Image(image_format=mp.ImageFormat.SRGB, data=cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB))
        del bgr  # 사람 영상은 여기서 버린다
        ts = i * 33 + 1
        p = pose.detect_for_video(img, ts)
        f = face.detect_for_video(img, ts)
        canvas = np.full((h, w, 3), (28, 14, 12), np.uint8)  # BGR
        pt = lambda lm: (int(lm.x * w), int(lm.y * h))  # noqa: E731
        if p.pose_landmarks:
            lm = p.pose_landmarks[0]
            for a, b in bones:
                if lm[a].visibility > 0.3 and lm[b].visibility > 0.3:
                    cv2.line(canvas, pt(lm[a]), pt(lm[b]), (255, 200, 120), 3, cv2.LINE_AA)
            for j in (11, 12, 13, 14, 15, 16):
                if lm[j].visibility > 0.3:
                    cv2.circle(canvas, pt(lm[j]), 4, (255, 255, 255), -1, cv2.LINE_AA)
        if f.face_landmarks:
            fl = f.face_landmarks[0]
            for group, col in face_lines:
                for c in group:
                    cv2.line(canvas, pt(fl[c.start]), pt(fl[c.end]), col, 1, cv2.LINE_AA)
        elif p.pose_landmarks:
            lm = p.pose_landmarks[0]  # 얼굴을 못 찾으면 머리 자리에 타원
            r = int(abs(lm[7].x - lm[8].x) * w * 0.9 + 8)
            cv2.ellipse(canvas, pt(lm[0]), (r, int(r * 1.2)), 0, 0, 360, (255, 200, 120), 2, cv2.LINE_AA)
        writer.write(canvas)
    writer.release()
