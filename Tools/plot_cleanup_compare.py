"""클린업 설정 비교 표(results.csv)를 차트로 그린다(#119). 표준 라이브러리만 쓴다.

위 칸은 결함별 복귀 최대 튐(°/프레임), 아래 칸은 결함별 떨림 RMS(°/s²)다. 막대 하나가 클린업 설정
하나다. 막대 위 수치는 results.md와 같은 자리에서 반올림한다(튐 소수 첫째, RMS 정수).
복귀 튐이 없는 결함(없음, 떨림)은 위 칸에 없다. 점선은 원본의 값이다: 위 칸은 같은 틱에서 원본이
움직인 최대, 아래 칸은 "없음 / 끔" 줄의 떨림 RMS다.

SVG를 그려 macOS의 qlmanage로 굽고 sips로 잘라 같은 폴더에 chart.png(1280×960)를 쓴다.
--svg를 주면 그 경로에 SVG도 남긴다(qlmanage가 없는 OS에서는 SVG만 쓰고 멈춘다).

    python3 Tools/plot_cleanup_compare.py
"""

import argparse
import csv
import shutil
import subprocess
import tempfile
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parent.parent
DIR = ROOT / "Docs" / "Evidence" / "2026-12-16-cleanup-compare"
CSV_PATH = DIR / "results.csv"
PNG_PATH = DIR / "chart.png"

WIDTH, HEIGHT = 1280, 960
FONT = "'Apple SD Gothic Neo', 'Noto Sans KR', sans-serif"
TEXT, TEXT_2, GRID, SURFACE = "#191919", "#666666", "#e6e6e6", "#ffffff"
# 끔은 비교의 바탕이라 회색, 켠 설정은 검증한 범주 색 1~4번을 차례로 쓴다.
SETTINGS = [
    ("끔", "#8a8a8a"),
    ("메우기만", "#257de0"),
    ("메우기+필터(기본 1 Hz, β 0.01)", "#f47230"),
    ("메우기+필터(0.5 Hz, β 0.01)", "#00b894"),
    ("메우기+필터(1 Hz, β 0.05)", "#6a4ce2"),
]
FAULTS = ["없음", "끊김", "가림", "떨림", "섞음"]


def load(path=CSV_PATH):
    """results.csv → {(결함, 설정): 줄}"""
    with open(path, encoding="utf-8", newline="") as f:
        return {(row["fault"], row["setting"]): row for row in csv.DictReader(f)}


def return_label(value):
    return f"{value:.1f}"


def rms_label(value):
    return f"{value:.0f}"


def return_series(rows):
    """복귀 튐이 있는 결함 → (원본 최대, [설정마다 값])"""
    series = []
    for fault in FAULTS:
        first = rows[(fault, SETTINGS[0][0])]
        if first["return_step_max_deg"] == "—":
            continue
        values = [float(rows[(fault, s)]["return_step_max_deg"]) for s, _ in SETTINGS]
        series.append((fault, float(first["reference_return_step_max_deg"]), values))
    return series


def rms_series(rows):
    return [(fault, [float(rows[(fault, s)]["jitter_rms_deg_per_s2"]) for s, _ in SETTINGS]) for fault in FAULTS]


def text(x, y, s, size=14, color=TEXT, anchor="start", weight="normal"):
    return (f'<text x="{x:.1f}" y="{y:.1f}" font-size="{size}" fill="{color}" text-anchor="{anchor}" '
            f'font-weight="{weight}">{escape(s)}</text>')


def text_width(s, size):
    """대략의 글자 폭. 한글은 글자 크기의 0.88배, 나머지는 0.42배로 본다."""
    return sum(size * (0.88 if "\uac00" <= c <= "\ud7a3" else 0.42) for c in s)


def label_box(x, y, s, size=12, color=TEXT, anchor="middle"):
    """바탕색 상자 위의 글자. 점선이 수치를 가로지르지 않게 한다."""
    w = text_width(s, size) + 4
    bx = {"middle": x - w / 2, "start": x - 2, "end": x - w + 2}[anchor]
    return (f'<rect x="{bx:.1f}" y="{y - size + 1:.1f}" width="{w:.1f}" height="{size + 3}" fill="{SURFACE}"/>'
            + text(x, y, s, size, color, anchor))


def bar(x, y, w, h, color):
    """위쪽만 4px 둥근 막대. 아래는 기준선에 붙는다."""
    r = min(4.0, w / 2, h)
    return (f'<path d="M{x:.1f},{y + h:.1f} V{y + r:.1f} Q{x:.1f},{y:.1f} {x + r:.1f},{y:.1f} '
            f'H{x + w - r:.1f} Q{x + w:.1f},{y:.1f} {x + w:.1f},{y + r:.1f} V{y + h:.1f} Z" fill="{color}"/>')


def dashed(x1, x2, y):
    return (f'<line x1="{x1:.1f}" x2="{x2:.1f}" y1="{y:.1f}" y2="{y:.1f}" '
            f'stroke="{TEXT}" stroke-width="1.5" stroke-dasharray="6 4"/>')


def panel(top, height, title, unit, groups, ticks, label, references, reference_label, reference_note):
    """groups: [(결함, [설정마다 값])], references: 결함마다 원본 값. 모두 같으면 칸을 가로지르는 한 줄."""
    left, right = 96, WIDTH - 104
    plot_top, plot_bottom = top + 64, top + height - 36
    scale = (plot_bottom - plot_top) / ticks[-1]
    grid = [text(left - 72, top + 16, title, 18, weight="bold"), text(left - 72, top + 36, unit, 13, TEXT_2),
            text(WIDTH - 24, top + 36, reference_note, 13, TEXT_2, "end")]
    for t in ticks:
        y = plot_bottom - t * scale
        grid.append(f'<line x1="{left}" x2="{right}" y1="{y:.1f}" y2="{y:.1f}" stroke="{GRID}" stroke-width="1"/>')
        grid.append(text(left - 10, y + 4, f"{t:,}", 12, TEXT_2, "end"))
    bars, refs, labels = [], [], []
    shared = len(set(references)) == 1
    group_w = (right - left) / len(groups)
    bar_w = min(44.0, (group_w - 48) / len(SETTINGS) - 2)
    for i, (fault, values) in enumerate(groups):
        gx = left + i * group_w
        span = len(values) * bar_w + (len(values) - 1) * 2
        x0 = gx + (group_w - span) / 2
        ref_y = plot_bottom - references[i] * scale
        for j, v in enumerate(values):
            x = x0 + j * (bar_w + 2)
            h = v * scale
            bars.append(bar(x, plot_bottom - h, bar_w, h, SETTINGS[j][1]))
            # 수치 칸(기준선 위 12px, 아래 3px)이 점선에 걸리면 점선 바로 위로 올린다.
            y = plot_bottom - h - 6
            if y - 14 <= ref_y <= y + 5:
                y = ref_y - 5
            labels.append(label_box(x + bar_w / 2, y, label(v)))
        labels.append(text(gx + group_w / 2, plot_bottom + 24, fault, 16, TEXT, "middle", "bold"))
        if not shared:
            y = plot_bottom - references[i] * scale
            refs.append(dashed(x0 - 8, x0 + span + 8, y))
            labels.append(label_box(x0 + span + 12, y + 4, f"원본 {reference_label(references[i])}", 12, TEXT_2, "start"))
    if shared:
        y = plot_bottom - references[0] * scale
        refs.append(dashed(left, right, y))
        labels.append(label_box(right + 8, y + 4, f"원본 {reference_label(references[0])}", 12, TEXT_2, "start"))
    axis = f'<line x1="{left}" x2="{right}" y1="{plot_bottom}" y2="{plot_bottom}" stroke="{TEXT_2}" stroke-width="1"/>'
    return grid + bars + [axis] + refs + labels


def svg(rows):
    # qlmanage는 정사각형 썸네일을 만들어 가로로 긴 그림의 양옆을 잘라 낸다. 그래서 캔버스를 정사각형으로
    # 두고 그림을 가운데 놓은 뒤, to_png에서 위아래 여백을 잘라 낸다.
    pad = (WIDTH - HEIGHT) / 2
    out = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{WIDTH}" height="{WIDTH}" '
           f'viewBox="0 {-pad:.0f} {WIDTH} {WIDTH}" font-family="{FONT}">',
           f'<rect y="{-pad:.0f}" width="{WIDTH}" height="{WIDTH}" fill="{SURFACE}"/>',
           f'<rect width="{WIDTH}" height="{HEIGHT}" fill="{SURFACE}"/>',
           text(24, 40, "클린업 설정 비교: 결함별 복귀 튐과 떨림", 24, weight="bold"),
           text(24, 66, "같은 녹화 구간(800틱, 30 fps)과 시드 24의 결함, 아바타 두 명의 주요 뼈 9개. "
                        "발 고정 끔. 실행 라벨 78-cleanup-compare-1", 13, TEXT_2)]
    # 범례: 한 줄, 색 사각형과 설정 이름
    x = 24
    for name, color in SETTINGS:
        out.append(f'<rect x="{x}" y="86" width="14" height="14" rx="3" fill="{color}"/>')
        out.append(text(x + 20, 98, name, 14))
        x += 20 + text_width(name, 14) + 28
    returns = return_series(rows)
    out += panel(122, 380, "복귀 최대 튐", "°/프레임, 결함이 끝나고 돌아오는 순간 관절 하나가 한 프레임에 돈 최대",
                 [(f, v) for f, _, v in returns], [0, 25, 50, 75, 100, 125, 150], return_label,
                 [r for _, r, _ in returns], return_label, "점선: 같은 틱에서 원본이 움직인 최대")
    out += panel(530, 400, "떨림 RMS", "°/s², 관절 회전의 각가속도 RMS(작을수록 덜 떤다)",
                 rms_series(rows), [0, 2000, 4000, 6000, 8000, 10000], rms_label,
                 [float(rows[("없음", "끔")]["jitter_rms_deg_per_s2"])] * len(FAULTS), rms_label,
                 "점선: 결함 없는 원본 춤의 값")
    out.append(text(WIDTH - 24, HEIGHT - 10, "자료: results.csv · 그림: Tools/plot_cleanup_compare.py", 12, TEXT_2, "end"))
    out.append("</svg>")
    return "\n".join(out) + "\n"


def to_png(svg_path, png_path, width=WIDTH):
    """macOS Quick Look으로 SVG를 PNG로 굽는다. 다른 OS에서는 SVG만 남긴다."""
    if shutil.which("qlmanage") is None:
        raise SystemExit("qlmanage가 없다(macOS 전용). --svg로 남긴 SVG를 다른 도구로 PNG로 바꾼다.")
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run(["qlmanage", "-t", "-s", str(width), "-o", tmp, str(svg_path)],
                       check=True, capture_output=True)
        shutil.move(str(Path(tmp) / (Path(svg_path).name + ".png")), str(png_path))
    subprocess.run(["sips", "-c", str(HEIGHT), str(width), str(png_path)], check=True, capture_output=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--svg", type=Path, help="SVG도 이 경로에 남긴다")
    args = parser.parse_args()
    document = svg(load())
    if args.svg:
        args.svg.write_text(document, encoding="utf-8")
        print(args.svg)
    with tempfile.TemporaryDirectory() as tmp:
        svg_path = Path(tmp) / "chart.svg"
        svg_path.write_text(document, encoding="utf-8")
        to_png(svg_path, PNG_PATH)
    print(PNG_PATH.relative_to(ROOT))


if __name__ == "__main__":
    main()
