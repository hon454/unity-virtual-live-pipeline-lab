"""되살린 진행판의 탭 하나를 그려 타임랩스 GIF와 정지 화면 PNG를 만든다(이슈 #296).

    python3 Tools/board_history/render.py --records <조정 세션의 로컬 세션 기록 폴더> --slug <진행판 아티팩트 slug> \\
        --tab M4 --work <작업 폴더> --gif <타임랩스>.gif --still-seq <순번> --still <정지 화면>.png

- replay.py가 세션 기록의 게시와 수정을 다시 적용해 판마다의 페이지를 되살린다. 여기서는 탭의 글이 바뀐 판만
  골라(그 탭이 처음 생긴 판부터 닫힌 이슈 수가 전체와 같아지는 판까지) 헤드리스 Chrome으로 `#탭`을 열어 위쪽 한
  화면을 찍고, 고르게 고른 프레임을 ffmpeg로 GIF로 잇는다. 마지막 프레임은 --hold 초만큼 머문다.
- 되살린 페이지는 고치지 않고 그대로 연다. 사슬이 끊긴 구간은 건너뛰고 끝에 적는다.
- --list만 주면 그리지 않고 상태 목록(순번, 시각, 닫힌 수 / 전체, 기다리는 결정, 도는 세션)을 찍는다. 정지 화면
  후보를 고르는 데 쓴다. --still-seq의 판은 타임랩스 프레임에 꼭 넣는다.
- 세션 기록에는 진행판 밖의 내용이 많다. 이 스크립트는 진행판 호출만 읽고, 작업 폴더(되살린 중간 페이지와
  프레임)는 저장소 밖에 둔다. 페이지가 웹 글꼴을 불러오므로 네트워크가 있어야 같은 그림이 나온다.
"""

import argparse
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))

from board_history import replay  # noqa: E402

CHROME = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"
GIF_WIDTH = 960  # Evidence GIF 규칙
STILL_WIDTH = 1280  # Evidence PNG 규칙


def until_done(states):
    """닫힌 수가 전체와 같아지는 첫 상태까지만 남긴다(끝난 뒤의 손질은 타임랩스에 넣지 않는다)."""
    for index, (_, summary) in enumerate(states):
        if summary["total"] and summary["closed"] == summary["total"]:
            return states[:index + 1]
    return states


def screenshot(chrome, page, tab, png, width, height, budget_ms):
    """page(file)를 #tab으로 열어 위쪽 한 화면을 png로 찍는다. 가상 시간으로 글꼴과 스크립트가 끝나기를 기다린다."""
    command = [chrome, "--headless=new", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=1",
               f"--window-size={width},{height}", f"--virtual-time-budget={budget_ms}",
               f"--screenshot={png}", f"{page.resolve().as_uri()}#{tab}"]
    for attempt in range(3):  # 헤드리스 Chrome이 가끔 찍기 전에 죽는다. 같은 페이지를 다시 찍는다
        done = subprocess.run(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=120)
        if done.returncode == 0 and Path(png).exists():
            return
    raise RuntimeError(f"Chrome이 {page.name}을 찍지 못했다(종료 코드 {done.returncode})")


def gif_command(frames_txt, gif, width):
    """프레임 목록(ffconcat)을 한 팔레트의 GIF로 잇는 ffmpeg 명령. 화면 글자가 뭉개지지 않게 디더를 쓰지 않는다."""
    graph = (f"scale={width}:-2:flags=lanczos,split[a][b];[a]palettegen=max_colors=128:stats_mode=full[p];"
             f"[b][p]paletteuse=dither=none:diff_mode=rectangle")
    return ["ffmpeg", "-v", "error", "-y", "-f", "concat", "-safe", "0", "-i", str(frames_txt),
            "-filter_complex", graph, "-fps_mode", "vfr", "-loop", "0", str(gif)]


def frames_file(pngs, frame_s, hold_s):
    """ffconcat 글: 프레임마다 frame_s초, 마지막은 hold_s초. 마지막 줄은 concat이 끝 길이를 지키게 한 번 더 적는다."""
    lines = ["ffconcat version 1.0"]
    for index, png in enumerate(pngs):
        last = index == len(pngs) - 1
        lines += [f"file '{png}'", f"duration {hold_s if last else frame_s:g}"]
    lines.append(f"file '{pngs[-1]}'")
    return "\n".join(lines) + "\n"


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--records", required=True, type=Path, help="세션 기록(*.jsonl)이 있는 폴더")
    p.add_argument("--slug", required=True, help="진행판 아티팩트의 slug")
    p.add_argument("--tab", default="M4", help="그릴 탭(URL 해시)")
    p.add_argument("--list", action="store_true", help="그리지 않고 탭의 상태 목록만 찍는다")
    p.add_argument("--work", type=Path, help="되살린 페이지와 프레임을 둘 폴더(저장소 밖)")
    p.add_argument("--gif", type=Path, help="타임랩스 GIF")
    p.add_argument("--still-seq", type=int, help="정지 화면으로 남길 판의 순번")
    p.add_argument("--still", type=Path, help="정지 화면 PNG")
    p.add_argument("--frames", type=int, default=70, help="타임랩스에 넣을 상태 수")
    p.add_argument("--frame-s", type=float, default=0.12, help="프레임 하나의 길이(초)")
    p.add_argument("--hold", type=float, default=1.2, help="마지막 프레임이 머무는 길이(초)")
    p.add_argument("--width", type=int, default=STILL_WIDTH, help="찍는 창의 폭")
    p.add_argument("--height", type=int, default=800, help="찍는 창의 높이(위쪽 한 화면)")
    p.add_argument("--budget-ms", type=int, default=6000, help="찍기 전에 기다리는 가상 시간")
    p.add_argument("--chrome", default=CHROME)
    args = p.parse_args(argv)

    history = replay.load(args.records, args.slug)
    breaks = replay.replay(history)
    restored = sum(item.html is not None for item in history)
    print(f"성공한 게시 {len(history)}판, 되살린 판 {restored}판, 끊긴 구간 {len(breaks)}곳")
    for gap in breaks:
        print(f"  끊김: 순번 {gap.first_seq}~{gap.last_seq}: {gap.reason}")
    states = until_done(replay.tab_states(history, args.tab))
    print(f"{args.tab} 탭이 바뀐 상태 {len(states)}개")
    if not states:
        return 1
    if args.list:
        for item, s in states:
            print(f"  {item.seq:4d}  {item.at}  {s['closed']} / {s['total']}  결정 {s['waiting']}  세션 {s['running']}  {s['status']}")
        return 0
    if not args.work or not (args.gif or args.still):
        p.error("--work와 --gif 또는 --still이 필요하다")

    seqs = [item.seq for item, _ in states]
    keep = []
    if args.still_seq is not None:
        if args.still_seq not in seqs:
            p.error(f"순번 {args.still_seq}은 {args.tab} 탭이 바뀐 상태가 아니다")
        keep = [seqs.index(args.still_seq)]
    picked = replay.pick_evenly(len(states), args.frames, keep)
    args.work.mkdir(parents=True, exist_ok=True)
    pngs = []
    for index in picked:
        item, _ = states[index]
        page = args.work / f"board-{item.seq:04d}.html"
        png = args.work / f"board-{item.seq:04d}.png"
        page.write_text(item.html, encoding="utf-8")
        screenshot(args.chrome, page, args.tab, png, args.width, args.height, args.budget_ms)
        pngs.append(png.resolve())
    first, last = states[picked[0]], states[picked[-1]]
    print(f"프레임 {len(pngs)}장: 순번 {first[0].seq}({first[1]['closed']} / {first[1]['total']}, {first[0].at})"
          f" ~ {last[0].seq}({last[1]['closed']} / {last[1]['total']}, {last[0].at})")
    if args.gif:
        listing = args.work / "frames.txt"
        listing.write_text(frames_file(pngs, args.frame_s, args.hold), encoding="utf-8")
        subprocess.run(gif_command(listing, args.gif, GIF_WIDTH), check=True)
        length = (len(pngs) - 1) * args.frame_s + args.hold
        print(f"{args.gif}: {length:.2f}초, {args.gif.stat().st_size / 1e6:.2f} MB")
    if args.still:
        if args.still_seq is None:
            p.error("--still에는 --still-seq가 필요하다")
        source = args.work / f"board-{args.still_seq:04d}.png"
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(source), "-vf",
                        f"scale={STILL_WIDTH}:-2:flags=lanczos", "-frames:v", "1", "-update", "1", str(args.still)],
                       check=True)
        print(f"{args.still}: 순번 {args.still_seq}, {args.still.stat().st_size / 1e6:.2f} MB")
    return 0


if __name__ == "__main__":
    sys.exit(main())
