"""시연 편집의 시간표(이슈 #256): 대본(Tools/demo_scripts/*.json)에서 장면 자막과 단계, 영상 시각, ffmpeg 필터를 만든다.

표준 라이브러리만 쓴다(테스트가 시스템 python3으로 돈다). 그림을 그리는 것은 make_overlays.py다.

- 장면 경계와 순서는 대본의 장면 그대로다.
- 단계는 장면 시작과 동작 시각에서 나뉜다. 입력 전환 1초 안에 오는 컷은 그 입력 단계에 묶는다(입력을 바꾸며
  구도도 바꾸는 한 순간이라 1초짜리 단계를 따로 두지 않는다).
- 단계 글은 동작에서 만든다. 결함을 넣을 때 그 결함을 맡는 클린업이 꺼져 있으면 "전", 결함이 있는 동안 그 클린업을
  켜면 "후"다. 자막 파일(captions)이 장면 제목·설명과 단계 글을 덮어쓸 수 있다.
- 시각: 영상 시각 = 대본 시각 + lead. lead = (원본에서 대본 0초의 시각) − (잘라 낸 시작).
"""

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

import demo_script  # noqa: E402

FAULT_NAMES = {"dropout": "끊김", "occlusion": "가림", "jitter": "떨림"}
# 결함 → 그 결함을 메우는 클린업 단추(전후를 가르는 데 쓴다)
FAULT_CLEANUP = {"dropout": "clean", "occlusion": "clean", "jitter": "smooth"}
CUT_FOLLOWS_INPUT = 1.0  # 입력 전환 뒤 이 초 안의 컷은 입력 단계에 묶는다


class Step:
    def __init__(self, start, end, label, kind=None):
        self.start = start
        self.end = end
        self.label = label
        self.kind = kind  # None, "before", "after"

    def __repr__(self):
        return f"Step({self.start}, {self.end}, {self.label!r}, {self.kind!r})"


class Caption:
    """장면 하나의 자막. steps는 시각 순서이고 장면 시작에서 끝까지 빈틈없이 잇는다."""

    def __init__(self, index, at, end, title, desc, steps):
        self.index = index
        self.at = at
        self.end = end
        self.title = title
        self.desc = desc
        self.steps = steps


def _num(value):
    return int(value) if float(value).is_integer() else value


def _key(value):
    return str(_num(value))


def _join_faults(kinds):
    return "·".join(FAULT_NAMES[k] for k in kinds)


def step_groups(scene):
    """장면의 동작을 단계 시작 시각으로 묶는다: [(시작, [동작...])]. 첫 묶음은 장면 시작이다(동작이 없을 수 있다)."""
    groups = [[scene.at, []]]
    last_input = None
    for action in scene.actions:
        start, actions = groups[-1]
        follows = (action.kind == "cut" and last_input is not None
                   and action.at - last_input <= CUT_FOLLOWS_INPUT and start == last_input)
        if action.at == start or follows:
            actions.append(action)
        else:
            groups.append([action.at, [action]])
        if action.kind == "input":
            last_input = action.at
    return [(start, actions) for start, actions in groups]


class _State:
    def __init__(self):
        self.input = None
        self.cleanup = {name: spec[2] for name, spec in demo_script.CLEANUP_SWITCHES.items()}
        self.faults = []

    def label(self, actions):
        """동작 묶음의 단계 글과 종류. 상태를 그 뒤로 옮긴다."""
        parts = []
        kind = None
        inputs = [a for a in actions if a.kind == "input"]
        for a in inputs:
            parts.append(f"입력 {self.input} → {a.value}" if self.input else f"입력 {a.value}")
            self.input = a.value
        for a in actions:
            if a.kind == "cut":
                parts.append(f"디렉터 컷 → {a.value}")
        faults_on = [a.value for a in actions if a.kind == "fault" and a.on]
        faults_off = [a.value for a in actions if a.kind == "fault" and not a.on]
        cleanups = [a for a in actions if a.kind == "cleanup"]
        for a in cleanups:
            self.cleanup[a.value] = a.on
        handled = set()
        if faults_on:
            guards = [FAULT_CLEANUP[k] for k in faults_on]
            off = [g for g in dict.fromkeys(guards) if not self.cleanup[g]]
            if off:
                names = " · ".join(f"{demo_script.CLEANUP_SWITCHES[g][3]} 끔" for g in off)
                parts.append(f"전 · {names} + {_join_faults(faults_on)}")
                kind = "before"
            else:
                parts.append(f"{_join_faults(faults_on)} 넣음")
            self.faults += [k for k in faults_on if k not in self.faults]
        for a in cleanups:
            if a.on:
                covered = [k for k in self.faults if FAULT_CLEANUP[k] == a.value]
                if covered:
                    parts.append(f"후 · {demo_script.CLEANUP_SWITCHES[a.value][3]} 켬 + {_join_faults(covered)}")
                    kind = kind or "after"
                    handled.add(a.value)
        for a in cleanups:
            if a.value not in handled:
                parts.append(f"{demo_script.CLEANUP_SWITCHES[a.value][3]} {'켬' if a.on else '끔'}")
        if faults_off:
            parts.append(f"{_join_faults(faults_off)} 뺌")
            self.faults = [k for k in self.faults if k not in faults_off]
        return " · ".join(parts), kind


def load_captions(path):
    """자막 파일: {"scenes": {"<장면 시작 초>": {"title", "desc", "steps": {"<단계 시작 초>": "글"}}}}."""
    if path is None:
        return {}
    with open(path, encoding="utf-8") as fh:
        return json.load(fh).get("scenes", {})


def build_captions(script, captions=None):
    """대본에서 장면 자막과 단계를 만든다. 자막 파일에 없는 단계 시각을 덮어쓰려 하면 ValueError."""
    captions = captions or {}
    state = _State()
    known = {_key(s.at) for s in script.scenes}
    unknown = set(captions) - known
    if unknown:
        raise ValueError(f"자막 파일의 장면 시각이 대본에 없다: {sorted(unknown)}")
    result = []
    for scene in script.scenes:
        over = captions.get(_key(scene.at), {})
        groups = step_groups(scene)
        starts = [g[0] for g in groups]
        step_over = over.get("steps", {})
        bad = set(step_over) - {_key(s) for s in starts}
        if bad:
            raise ValueError(f"장면 {scene.index + 1}: 자막 파일의 단계 시각이 단계 시작이 아니다: {sorted(bad)}")
        steps = []
        for i, (start, actions) in enumerate(groups):
            end = starts[i + 1] if i + 1 < len(starts) else scene.end
            label, kind = state.label(actions)
            label = step_over.get(_key(start), label) or scene.title
            steps.append(Step(_num(start), _num(end), label, kind))
        result.append(Caption(scene.index, _num(scene.at), _num(scene.end), over.get("title", scene.title),
                              over.get("desc", scene.screen), steps))
    return result


def input_spans(script):
    """입력마다 무대에 들어온 구간: [(입력, 시작, 끝)] 대본 시각."""
    spans = []
    for action in script.actions:
        if action.kind != "input":
            continue
        if spans and spans[-1][0] == action.value:
            continue
        if spans:
            spans[-1][2] = action.at
        spans.append([action.value, action.at, script.length])
    return [tuple(s) for s in spans]


def webcam_span(script):
    """웹캠 입력 구간(시작, 끝). 없으면 None. 둘 이상이면 랜드마크 영상 하나로 덮을 수 없어 ValueError."""
    spans = [(a, b) for name, a, b in input_spans(script) if name == "webcam"]
    if len(spans) > 1:
        raise ValueError("웹캠 구간이 둘 이상이다. 편집은 한 구간만 다룬다")
    return spans[0] if spans else None


def lead(trim_start, script_zero):
    """영상 시각 − 대본 시각."""
    return round(script_zero - trim_start, 3)


def video_time(script_t, lead_s):
    return round(script_t + lead_s, 3)


def segments(captions):
    """자막 그림 하나가 덮는 구간: [(그림 번호, 장면 번호, 단계)] 순서대로."""
    out = []
    for cap in captions:
        for step in cap.steps:
            out.append((len(out), cap.index, step))
    return out


def _fmt(t):
    return f"{t:g}"


def filter_graph(captions, length, lead_s, clip_length, webcam=None, playhead_y=690, bar_x=660, bar_w=1240,
                 webcam_xy=(1518, 48)):
    """ffmpeg filter_complex. 입력 순서: 0 원본, 1 static.png, 2 playhead.png, 3 webcam-frame.png,
    4 webcam-skel.mp4, 5부터 cap-XX.png. webcam은 대본 시각 (시작, 끝) 또는 None."""
    segs = segments(captions)
    parts = ["[0:v]fps=30[v0]", "[v0][1:v]overlay=0:0[v1]"]
    prev = "v1"
    for n, _, step in segs:
        a = video_time(step.start, lead_s)
        b = clip_length + 1 if n == len(segs) - 1 else video_time(step.end, lead_s)
        label = f"c{n + 5}"
        parts.append(f"[{prev}][{n + 5}:v]overlay=0:0:enable='between(t,{_fmt(a)},{_fmt(b)})'[{label}]")
        prev = label
    parts.append(f"[{prev}][2:v]overlay=x='{bar_x}+{bar_w}*(t-{_fmt(lead_s)})/{_fmt(length)}-3':y={playhead_y}"
                 f":enable='gte(t,{_fmt(lead_s)})'[p]")
    prev = "p"
    if webcam:
        a, b = (_fmt(video_time(t, lead_s)) for t in webcam)
        parts.append(f"[p][4:v]overlay=x={webcam_xy[0]}:y={webcam_xy[1]}:enable='between(t,{a},{b})'"
                     f":eof_action=pass[w]")
        parts.append(f"[w][3:v]overlay=0:0:enable='between(t,{a},{b})',format=yuv420p[out]")
    else:
        parts.append("[p]format=yuv420p[out]")
    return ";".join(parts)
