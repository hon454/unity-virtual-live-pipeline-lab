"""시연 테이크를 편집한다(이슈 #256): 소리를 빼고, 네 칸 외곽선과 라벨, 장면 자막과 단계, 진행 막대, 웹캠 장면의
랜드마크 칸을 겹친다. 장면과 단계는 대본에서, 장면 제목과 설명은 자막 파일에서 읽는다. 웹캠 가상 환경으로 돈다.

    Tools/webcam/.venv/bin/python Tools/demo_edit/edit_demo.py \\
        --take Logs/m5-demo/<테이크>.mov --webcam-video Logs/m5-demo/webcam-source.mp4 \\
        --script Tools/demo_scripts/m5.json --captions Tools/demo_edit/m5_captions.json \\
        --trim-start 4.45 --script-zero 4.95 \\
        --out Logs/m5-demo/<테이크>-edit.mp4 --evidence Docs/Evidence/<날짜>-m5-demo/demo.mp4

- --script-zero: 원본에서 대본 0초의 시각. 진행 기록의 동작 시각과 콘솔이 바뀌는 프레임(입력 단추 등)을 맞대 찾는다.
- --trim-start: 원본에서 잘라 낼 시작. 편집본은 대본 0초보다 (script-zero − trim-start)초 앞에서 시작한다.
- --webcam-start: 웹캠 장면 시작에 들어간 웹캠 원본의 시각. 주지 않으면 sync_webcam으로 찾는다(1\\~2분).
- --evidence: 주면 편집본을 Evidence 영상 규칙(H.264 yuv420p, 30 fps, 소리 없음, +faststart)으로 한 번 더 만든다.
- 사람 얼굴이 담긴 웹캠 원본은 랜드마크를 읽는 데만 쓰고, 편집본과 작업 폴더에는 선만 남는다.
"""

import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
sys.path.insert(0, str(HERE.parent))

import demo_script  # noqa: E402
from demo_edit import timeline  # noqa: E402

EVIDENCE_CRF = 31  # 1920 폭, 151초가 10 MB 아래(9.5 MB)에 들고 콘솔 글자가 읽히는 값(이슈 #256)


def ffmpeg_inputs(take, trim_start, clip_length, work, n_caps, webcam_video_start):
    args = ["-ss", f"{trim_start:g}", "-t", f"{clip_length:g}", "-i", str(take),
            "-i", str(work / "static.png"), "-i", str(work / "playhead.png"), "-i", str(work / "webcam-frame.png")]
    if webcam_video_start is not None:
        args += ["-itsoffset", f"{webcam_video_start:g}", "-i", str(work / "webcam-skel.mp4")]
    else:
        args += ["-f", "lavfi", "-t", "1", "-i", "color=black:s=16x16"]  # 자리만 채운다(필터가 쓰지 않음)
    for n in range(n_caps):
        args += ["-i", str(work / f"cap-{n:02d}.png")]
    return args


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--take", required=True, type=Path, help="OBS 원본 테이크")
    p.add_argument("--script", required=True, type=Path, help="대본 JSON")
    p.add_argument("--captions", type=Path, help="장면 자막 JSON(Tools/demo_edit/m5_captions.json)")
    p.add_argument("--trim-start", required=True, type=float, help="원본에서 잘라 낼 시작(초)")
    p.add_argument("--script-zero", required=True, type=float, help="원본에서 대본 0초의 시각(초)")
    p.add_argument("--length", type=float, help="편집본 길이(초). 없으면 대본 길이 + 앞뒤 여유")
    p.add_argument("--webcam-video", type=Path, help="웹캠 장면에 넣은 원본(사람 얼굴이 담김, 커밋하지 않는다)")
    p.add_argument("--webcam-start", type=float, help="웹캠 장면 시작에 들어간 원본 시각(초)")
    p.add_argument("--models", type=Path, default=ROOT / "Tools/webcam/models", help="MediaPipe 모델 폴더")
    p.add_argument("--font", default=None, help="글꼴 파일(기본 macOS 기본 한글 글꼴, make_overlays.FONT)")
    p.add_argument("--work", type=Path, help="겹칠 그림을 둘 폴더(없으면 임시 폴더)")
    p.add_argument("--out", required=True, type=Path, help="편집본 mp4")
    p.add_argument("--crf", type=int, default=20, help="편집본 CRF")
    p.add_argument("--evidence", type=Path, help="Evidence 규칙으로 한 번 더 만들 mp4")
    p.add_argument("--evidence-crf", type=int, default=EVIDENCE_CRF)
    p.add_argument("--evidence-width", type=int, default=1920)
    p.add_argument("--dry-run", action="store_true", help="그림만 만들고 ffmpeg 명령을 찍는다")
    args = p.parse_args(argv)

    import make_overlays  # 웹캠 가상 환경의 Pillow·OpenCV가 필요하다

    font = args.font or make_overlays.FONT
    script = demo_script.load(args.script)
    captions = timeline.build_captions(script, timeline.load_captions(args.captions))
    lead = timeline.lead(args.trim_start, args.script_zero)
    clip_length = args.length or round(script.length + lead + 0.5, 3)
    span = timeline.webcam_span(script)

    work = args.work or Path(tempfile.mkdtemp(prefix="demo-edit-"))
    work.mkdir(parents=True, exist_ok=True)
    make_overlays.draw_static(work, font)
    n_caps = make_overlays.draw_captions(work, captions, script.length, font)
    make_overlays.draw_webcam_frame(work, font)
    webcam_video_start = None
    if span:
        if not args.webcam_video:
            p.error("대본에 웹캠 장면이 있어 --webcam-video가 필요하다")
        start = args.webcam_start
        if start is None:
            import sync_webcam
            take_span = (span[0] + args.script_zero, span[1] + args.script_zero)
            start, corr = sync_webcam.find_start(args.webcam_video, args.take, args.models, take_span)
            print(f"웹캠 시점: 대본 {span[0]:g}초 = 원본 {start:.2f}초 (상관 {corr:.3f})")
        make_overlays.render_webcam_skeleton(work, args.webcam_video, args.models, start, span[1] - span[0])
        webcam_video_start = timeline.video_time(span[0], lead)

    graph = timeline.filter_graph(captions, script.length, lead, clip_length, span,
                                  playhead_y=make_overlays.PLAYHEAD_Y, bar_x=make_overlays.BAR_X,
                                  bar_w=make_overlays.BAR_W, webcam_xy=(make_overlays.WEBCAM_X, make_overlays.WEBCAM_Y))
    inputs = ffmpeg_inputs(args.take, args.trim_start, clip_length, work, n_caps, webcam_video_start)
    (work / "cmd.json").write_text(json.dumps({"inputs": inputs, "filter": graph}, ensure_ascii=False, indent=1))
    edit = ["ffmpeg", "-y", "-v", "error", *inputs, "-filter_complex", graph, "-map", "[out]",
            "-c:v", "libx264", "-crf", str(args.crf), "-preset", "medium", "-pix_fmt", "yuv420p", "-an",
            "-movflags", "+faststart", str(args.out)]
    evidence = None
    if args.evidence:
        evidence = ["ffmpeg", "-y", "-v", "error", "-i", str(args.out),
                    "-vf", f"scale={args.evidence_width}:-2:flags=lanczos", "-r", "30", "-c:v", "libx264",
                    "-crf", str(args.evidence_crf), "-preset", "slow", "-tune", "animation", "-pix_fmt", "yuv420p",
                    "-an", "-movflags", "+faststart", str(args.evidence)]
    if args.dry_run:
        print("작업 폴더:", work)
        for cmd in (edit, evidence):
            if cmd:
                print(" ".join(cmd))
        return 0
    subprocess.run(edit, check=True)
    print("편집본:", args.out)
    if evidence:
        args.evidence.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(evidence, check=True)
        size = args.evidence.stat().st_size
        print(f"Evidence: {args.evidence} ({size / 1e6:.1f} MB)")
        if size > 10_000_000:
            print("10 MB를 넘는다. --evidence-crf를 올리거나 --evidence-width를 줄인다", file=sys.stderr)
            return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
