"""시연 대본(이슈 #212): 장면 순서와 초를 적은 JSON을 읽고, 녹화하는 동안 그 시각에 맞춰 입력 전환, 결함 켜고 끄기,
디렉터 컷을 넣는다. run_demo.py --role-session --demo-script <파일>이 부른다.

    python3 Tools/demo_script.py Tools/demo_scripts/m4.json         # 장면 표(Markdown)를 찍는다
    python3 Tools/demo_script.py Tools/demo_scripts/m4.json --timeline   # 동작을 시각 순서로 찍는다

대본 형식(JSON):

    {"title": "...", "length": 60,
     "scenes": [{"at": 0, "title": "...", "screen": "화면에 보일 것", "human": "사람이 할 일",
                 "actions": [{"at": 0, "input": "bvh"}, {"at": 4, "cut": "TwoShot"},
                             {"at": 42, "fault": "dropout", "on": true},
                             {"at": 44, "cleanup": "clean", "on": false}]}]}

- 시각(at)은 모두 대본 시작에서 잰 초다. 장면은 0초에서 시작해 차례로 늘고, 한 장면은 다음 장면의 시작(마지막은
  length)에서 끝난다. 동작은 제 장면 안에 있고 장면 안에서 시각 순서다.
- 첫 동작은 0초의 입력(input)이다. 그 입력으로 시작한다. 대본에 나오는 입력 모두를 처음 나온 순서로 함께 띄운다.
- 결함(fault)은 그때 무대에 들어오는 입력의 송신기에 건다. 추적기(webcam)에는 결함 제어가 없어 대본 오류다.
- 컷(cut)은 디렉터 앱의 카메라 칸 키(1, 2, 3)를 누른 것처럼 넣는다. 샷 이름과 키 순서는 CameraSection.Shots와 같다.
- 클린업(cleanup)은 운영자 콘솔 "클린업 · 보정" 칸의 단추(이슈 #259)를 켜거나 끈다: clean(메우기), smooth(떨림 필터),
  feet(발 고정), standby(대기 자세). 결함과 함께 써서 클린업 전후를 보인다. 대본을 시작하기 전에 대본이 건드리는
  단추를 기본값(메우기, 떨림 필터, 발 고정은 켬, 대기 자세는 끔)으로 맞춘다.

진행 방식(공통 코드를 바꾸지 않고 기존 제어 경로를 쓴다):
- 입력 전환: 에디터(오퍼레이터)의 운영자 콘솔 입력 칸 버튼(input-<이름>, 이슈 #182)에 `unity command script eval`로
  누름(NavigationSubmitEvent)을 보낸다. 사람이 버튼을 누른 것과 같은 길이다.
- 클린업: 같은 길로 클린업 칸의 단추(clean-motion 등)를 누른다. 무대의 값이 이미 바라는 값이면 누르지 않는다.
- 결함: 그 입력 송신기의 결함 제어 포트(Tools/sender_control.py, vlfc1)에 켜고 끄기를 보낸다. 콘솔의 결함 칸이
  묻는 바로 그 포트라 콘솔에도 그대로 보인다.
- 디렉터 컷: 맥용 디렉터 앱을 앞으로 가져와 숫자 키를 보낸다(osascript, System Events). 앱이 앞에 오지 않으면
  키를 보내지 않는다(다른 앱에 키가 가지 않게). 이 길은 손쉬운 사용(Accessibility) 권한이 필요하다. 컷은 Photon을
  지나 오퍼레이터 무대에 닿는지 에디터에서 읽어 확인한다.
웹캠 추적기가 준비되지 않았으면 웹캠 입력 전환만 건너뛰고(이전 입력이 이어진다) 그렇다고 알린다. 장면의 시각은 그대로다.
"""

import argparse
import json
import socket
import subprocess
import sys
import time
from pathlib import Path

import sender_control

# CameraSection.Shots의 순서. 디렉터 콘솔의 키 1, 2, 3이 이 순서로 컷한다(테스트가 C# 원본과 맞춰 본다).
SHOTS = ("Wide", "TwoShot", "LowAngle")
# macOS 가상 키 코드: 위쪽 숫자 줄 1, 2, 3(kVK_ANSI_1..3). Input System의 Digit1..3이다.
MAC_KEY_CODES = (18, 19, 20)
FAULT_KINDS = sender_control.KINDS
INPUT_NAMES = ("bvh", "mvn", "vmc", "webcam")  # run_demo.INPUTS의 이름(테스트가 맞춰 본다)
TRACKER_INPUTS = ("webcam",)  # 결함 제어가 없는 입력
# 클린업 단추: 대본 이름 → (콘솔 단추 이름, StageBootstrap 속성, 기본값, 콘솔 글). CleanupSection과 같다(테스트가 맞춰 본다).
CLEANUP_SWITCHES = {
    "clean": ("clean-motion", "CleanMotion", True, "메우기"),
    "smooth": ("smooth-motion", "SmoothMotion", True, "떨림 필터"),
    "feet": ("lock-feet", "LockFeet", True, "발 고정"),
    "standby": ("standby-pose", "StandbyPose", False, "대기 자세"),
}
ACTION_KINDS = ("input", "fault", "cut", "cleanup")
INPUT_BUTTON_PREFIX = "input-"  # SourceSection이 입력 버튼에 붙이는 이름
CONSOLE_UI_OBJECT = "OperatorConsoleUI"  # OperatorConsole이 UIDocument를 다는 자식 GameObject
DIRECTOR_HOLDS_CUTS = "[RoleSession] the director holds the camera cuts"
INPUT_SWITCHED = "[Input] switched motion input"


class ScriptError(Exception):
    """대본이 틀렸다. 메시지에 어디가 틀렸는지 쓴다."""


class Action:
    def __init__(self, at, kind, value, on=None, scene=0):
        self.at = at
        self.kind = kind  # "input", "fault", "cut", "cleanup"
        self.value = value  # 입력 이름, 결함 종류, 샷 이름, 클린업 단추
        self.on = on  # 결함과 클린업만: 켜기 True, 끄기 False
        self.scene = scene  # 장면 번호(0부터)
        self.target = None  # 결함만: 결함을 거는 입력(그때 무대에 들어오는 입력)

    def describe(self):
        if self.kind == "input":
            return f"입력 {self.value}"
        if self.kind == "fault":
            return f"결함 {self.value} {'켬' if self.on else '끔'} ({self.target})"
        if self.kind == "cleanup":
            return f"클린업 {CLEANUP_SWITCHES[self.value][3]} {'켬' if self.on else '끔'}"
        return f"디렉터 컷 {self.value} (키 {SHOTS.index(self.value) + 1})"


class Scene:
    def __init__(self, index, at, end, title, screen, human, actions):
        self.index = index
        self.at = at
        self.end = end
        self.title = title
        self.screen = screen
        self.human = human
        self.actions = actions


class Script:
    def __init__(self, title, length, scenes):
        self.title = title
        self.length = length
        self.scenes = scenes

    @property
    def actions(self):
        """모든 동작, 시각 순서(같은 시각은 대본에 적은 순서)."""
        return [a for scene in self.scenes for a in scene.actions]

    @property
    def inputs(self):
        """대본에 나오는 입력, 처음 나온 순서. 첫째가 시작 입력이다."""
        names = []
        for action in self.actions:
            if action.kind == "input" and action.value not in names:
                names.append(action.value)
        return names

    @property
    def has_cuts(self):
        return any(a.kind == "cut" for a in self.actions)

    def cleanup_switches(self):
        """대본이 건드리는 클린업 단추, 처음 나온 순서."""
        names = []
        for action in self.actions:
            if action.kind == "cleanup" and action.value not in names:
                names.append(action.value)
        return names

    def fault_targets(self):
        """결함을 거는 입력, 처음 나온 순서."""
        names = []
        for action in self.actions:
            if action.kind == "fault" and action.target not in names:
                names.append(action.target)
        return names


def _number(value, where):
    if isinstance(value, bool) or not isinstance(value, (int, float)) or value != value or value < 0:
        raise ScriptError(f"{where}: 0 이상의 수가 아니다: {value!r}")
    return float(value)


def _text(item, key, where, required=True):
    value = item.get(key, "")
    if not isinstance(value, str) or (required and not value.strip()):
        raise ScriptError(f"{where}: '{key}' 글이 없다")
    return value.strip()


def parse(data, inputs=INPUT_NAMES):
    """대본(JSON에서 읽은 dict)을 Script로. 틀리면 ScriptError."""
    if not isinstance(data, dict):
        raise ScriptError("대본은 JSON 객체여야 한다")
    title = _text(data, "title", "대본")
    length = _number(data.get("length"), "대본 length")
    if length <= 0:
        raise ScriptError("대본 length는 0보다 커야 한다")
    raw_scenes = data.get("scenes")
    if not isinstance(raw_scenes, list) or not raw_scenes:
        raise ScriptError("대본에 장면(scenes)이 없다")
    starts = []
    for i, item in enumerate(raw_scenes):
        if not isinstance(item, dict):
            raise ScriptError(f"장면 {i + 1}: 객체가 아니다")
        starts.append(_number(item.get("at"), f"장면 {i + 1} at"))
    if starts[0] != 0:
        raise ScriptError("첫 장면은 0초에서 시작해야 한다")
    for i in range(1, len(starts)):
        if starts[i] <= starts[i - 1]:
            raise ScriptError(f"장면 {i + 1}: 시작({starts[i]:g}초)이 앞 장면({starts[i - 1]:g}초)보다 늦어야 한다")
    if starts[-1] >= length:
        raise ScriptError(f"마지막 장면의 시작({starts[-1]:g}초)이 대본 길이({length:g}초) 안에 있어야 한다")

    scenes = []
    current = None  # 지금 무대에 들어오는 입력
    clean = CLEANUP_SWITCHES["clean"][2]  # 메우기가 켜져 있는가. 꺼져 있으면 떨림 필터 단추를 누를 수 없다
    for i, item in enumerate(raw_scenes):
        where = f"장면 {i + 1}"
        at = starts[i]
        end = starts[i + 1] if i + 1 < len(starts) else length
        actions = []
        last = at
        for j, raw in enumerate(item.get("actions") or []):
            spot = f"{where} 동작 {j + 1}"
            if not isinstance(raw, dict):
                raise ScriptError(f"{spot}: 객체가 아니다")
            when = _number(raw.get("at"), f"{spot} at")
            if not at <= when < end:
                raise ScriptError(f"{spot}: {when:g}초가 장면({at:g}~{end:g}초) 밖이다")
            if when < last:
                raise ScriptError(f"{spot}: {when:g}초가 앞 동작({last:g}초)보다 이르다")
            last = when
            kinds = [k for k in ACTION_KINDS if k in raw]
            if len(kinds) != 1:
                raise ScriptError(f"{spot}: {', '.join(ACTION_KINDS)} 가운데 하나만 준다")
            kind = kinds[0]
            value = raw[kind]
            on = None
            if kind == "input":
                if value not in inputs:
                    raise ScriptError(f"{spot}: 모르는 입력 {value!r} (고를 수 있는 입력: {', '.join(inputs)})")
            elif kind == "cut":
                if value not in SHOTS:
                    raise ScriptError(f"{spot}: 모르는 샷 {value!r} (고를 수 있는 샷: {', '.join(SHOTS)})")
            else:
                names = FAULT_KINDS if kind == "fault" else tuple(CLEANUP_SWITCHES)
                what = "결함" if kind == "fault" else "클린업 단추"
                if value not in names:
                    raise ScriptError(f"{spot}: 모르는 {what} {value!r} (고를 수 있는 {what}: {', '.join(names)})")
                on = raw.get("on")
                if not isinstance(on, bool):
                    raise ScriptError(f"{spot}: {what}에는 on(true 또는 false)을 준다")
            action = Action(when, kind, value, on, scene=i)
            if not scenes and not actions and (kind != "input" or when != 0):
                raise ScriptError("첫 동작은 0초의 입력(input)이어야 한다. 그 입력으로 시작한다")
            if kind == "input":
                current = value
            elif kind == "fault":
                if current in TRACKER_INPUTS:
                    raise ScriptError(f"{spot}: {current}에는 결함 제어가 없다(추적기는 실제 입력이다)")
                action.target = current
            elif kind == "cleanup":
                if value == "smooth" and not clean:
                    raise ScriptError(f"{spot}: 메우기(clean)가 꺼진 동안에는 떨림 필터(smooth) 단추를 누를 수 없다")
                if value == "clean":
                    clean = on
            actions.append(action)
        if i == 0 and not actions:
            raise ScriptError("첫 동작은 0초의 입력(input)이어야 한다. 그 입력으로 시작한다")
        scenes.append(Scene(i, at, end, _text(item, "title", where), _text(item, "screen", where),
                            _text(item, "human", where, required=False), actions))
    return Script(title, length, scenes)


def load(path, inputs=INPUT_NAMES):
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except OSError as e:
        raise ScriptError(f"대본을 읽지 못했다: {path}: {e.strerror or e}") from None
    except json.JSONDecodeError as e:
        raise ScriptError(f"대본이 JSON이 아니다: {path}: {e}") from None
    return parse(data, inputs)


def _seconds(value):
    return f"{value:g}"


def scene_table(script):
    """장면 표(Markdown). 녹화 안내 문서에 싣는 표와 같다(테스트가 맞춰 본다)."""
    lines = ["| 장면 | 초 | 화면에 보일 것 | 자동으로 일어날 일 | 사람이 할 일 |",
             "| --- | --- | --- | --- | --- |"]
    for scene in script.scenes:
        auto = "<br>".join(f"{_seconds(a.at)}초 {a.describe()}" for a in scene.actions) or "없음"
        # GFM은 한 문단의 ~ 둘을 취소선으로 그린다(writing.md). 표라서 \~로 쓴다.
        lines.append(f"| {scene.index + 1}. {scene.title} | {_seconds(scene.at)}\\~{_seconds(scene.end)} "
                     f"| {scene.screen} | {auto} | {scene.human or '없음'} |")
    return "\n".join(lines)


# --- 진행 -------------------------------------------------------------------------------------------------


class Stopped(Exception):
    """진행 중에 데모가 끝날 이유가 생겼다(송신기가 끝남, Play가 꺼짐 등). 이유는 메시지에 있다."""


class Runner:
    """대본의 동작을 시각에 맞춰 부른다. 동작을 하는 쪽(controls)과 시계는 바꿔 낄 수 있다.

    controls는 switch_input(name), set_fault(input, kind, on), cut(shot)을 가진다. 각각 (성공 여부, 한 줄 설명)을
    돌려주고, 결과를 나중에 확인할 동작은 셋째로 confirm()을 더 돌려준다. confirm()은 아직이면 None, 끝났으면
    (성공 여부, 설명)이다. 실패해도 대본은 멈추지 않고 다음 동작으로 간다(녹화를 끊지 않는다).
    확인(confirm)과 check()는 다음 동작까지 틈이 있을 때만 부른다. 둘 다 에디터에 묻느라 수백 ms가 걸리므로
    동작 시각을 밀지 않게 하려는 것이다. skip은 건너뛸 입력 이름이다. check()는 데모가 끝날 이유가 있으면 그 이유를,
    없으면 None을 돌려준다.
    """

    CONFIRM_MARGIN = 0.5  # 초. 다음 동작까지 이만큼 남아야 확인을 한 번 묻는다
    CHECK_MARGIN = 1.0  # 초. 다음 동작까지 이만큼 남아야 check()를 부른다

    def __init__(self, script, controls, out, clock=time.monotonic, sleep=time.sleep, skip=(), check=None,
                 poll=0.1, check_interval=1.0, label="장면", note=None):
        self.script = script
        self.label = label  # 기록에서 장면을 부르는 이름(안내 대본은 "단계")
        self.note = note  # note(scene)이 돌려준 글을 장면 시작 줄 끝에 붙인다(안내 대본의 "다음 단계")
        self.controls = controls
        self.out = out
        self.clock = clock
        self.sleep = sleep
        self.skip = set(skip)
        self.check = check
        self.poll = poll
        self.check_interval = check_interval
        self.results = []  # [동작, 계획 시각, 실제 시각, 성공(True/False/None=알림), 설명]
        self.pending = []  # (결과, confirm) 아직 확인하지 않은 동작
        self._start = None
        self._last_check = None

    def elapsed(self):
        return self.clock() - self._start

    def _confirm_one(self):
        result, confirm = self.pending[0]
        try:
            answer = confirm()
        except Exception as e:
            answer = (False, f"확인 오류: {e}")
        if answer is None:
            return
        self.pending.pop(0)
        ok, detail = answer
        result[3] = bool(ok)
        result[4] += f" · {detail}"
        self.out(f"[{self.elapsed():6.2f}초]   확인 {result[0].describe()}: {'완료' if ok else '실패'} · {detail}")

    def _wait_until(self, at, drain=False):
        while True:
            now = self.clock()
            left = self._start + at - now
            if left <= 0 and not (drain and self.pending):
                return
            if self.pending and (drain or left > self.CONFIRM_MARGIN):
                self._confirm_one()
                if not self.pending or left > 0:
                    continue
            if self.check is not None and left > self.CHECK_MARGIN and (
                    self._last_check is None or now - self._last_check >= self.check_interval):
                self._last_check = now
                reason = self.check()
                if reason:
                    raise Stopped(reason)
                continue
            if left > 0:
                self.sleep(min(self.poll, left))
            elif drain and self.pending:
                self.sleep(self.poll)

    def run(self, start=None):
        """start는 대본 0초의 시각(clock 기준). 주지 않으면 지금이다. 이미 지났으면 밀린 단계를 곧바로 부른다."""
        self._start = self.clock() if start is None else start
        self.out(f"대본 시작: {self.script.title} ({_seconds(self.script.length)}초, {self.label} {len(self.script.scenes)}개)")
        for scene in self.script.scenes:
            self._wait_until(scene.at)
            self.out(f"[{self.elapsed():6.2f}초] {self.label} {scene.index + 1} ({_seconds(scene.at)}~{_seconds(scene.end)}초): "
                     f"{scene.title}" + (f" · 사람: {scene.human}" if scene.human else "")
                     + (self.note(scene) if self.note else ""))
            for action in scene.actions:
                self._wait_until(action.at)
                started = self.elapsed()
                confirm = None
                if action.kind == "input" and action.value in self.skip:
                    ok, detail = None, "건너뜀(추적기 없음, 이전 입력이 이어진다)"
                else:
                    try:
                        answer = self._do(action)
                        ok, detail = bool(answer[0]), answer[1]
                        confirm = answer[2] if len(answer) > 2 and answer[0] else None
                    except Exception as e:  # 동작 하나의 실패가 녹화를 끊지 않게
                        ok, detail = False, f"오류: {e}"
                result = [action, action.at, started, ok, detail]
                self.results.append(result)
                if confirm is not None:
                    self.pending.append((result, confirm))
                mark = "알림" if ok is None else ("보냄" if confirm is not None else ("완료" if ok else "실패"))
                self.out(f"[{started:6.2f}초] (계획 {_seconds(action.at)}초, {started - action.at:+.2f}) "
                         f"{action.describe()}: {mark} · {detail}")
        self._wait_until(self.script.length)
        self._wait_until(self.script.length, drain=True)
        failed = sum(1 for r in self.results if r[3] is False)
        late = max((r[2] - r[1] for r in self.results), default=0.0)
        self.out(f"[{self.elapsed():6.2f}초] 대본 끝: 동작 {len(self.results)}개, 실패 {failed}개, 가장 늦은 동작 {late:+.2f}초")
        return failed

    def _do(self, action):
        if action.kind == "input":
            return self.controls.switch_input(action.value)
        if action.kind == "fault":
            return self.controls.set_fault(action.target, action.value, action.on)
        if action.kind == "cleanup":
            return self.controls.set_cleanup(action.value, action.on)
        return self.controls.cut(action.value)


# --- 실제 제어 경로 -----------------------------------------------------------------------------------------


def fault_request(kind, on):
    return f"{sender_control.PROTOCOL} set {kind} {1 if on else 0}"


def send_fault(port, kind, on, timeout=1.0, host="127.0.0.1"):
    """송신기 결함 제어 포트에 켜고 끄기를 보내고 응답 한 줄을 돌려준다. 응답이 없으면 None."""
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        sock.settimeout(timeout)
        sock.sendto(fault_request(kind, on).encode("ascii"), (host, port))
        data, _ = sock.recvfrom(sender_control.MAX_DATAGRAM)
        return data.decode("ascii", "replace").strip()
    except (socket.timeout, OSError):
        return None
    finally:
        sock.close()


def fault_reply_ok(reply, kind, on):
    """응답이 'vlfc1 state ... kind=1'처럼 바라는 상태를 보이면 True."""
    if not reply or not reply.startswith(f"{sender_control.PROTOCOL} state "):
        return False
    return f"{kind}={1 if on else 0}" in reply.split()


def switch_input_code(name):
    """에디터에서 콘솔 입력 버튼을 누르는 C# 스크립트. 결과는 '상태 지금입력' 한 줄."""
    return (
        "var go = UnityEngine.GameObject.Find(\"" + CONSOLE_UI_OBJECT + "\");\n"
        "if (go == null) return \"no-console -\";\n"
        "var root = go.GetComponent<UnityEngine.UIElements.UIDocument>().rootVisualElement;\n"
        "var button = UnityEngine.UIElements.UQueryExtensions.Q<UnityEngine.UIElements.Button>(root, \""
        + INPUT_BUTTON_PREFIX + name + "\");\n"
        "var selector = go.GetComponentInParent<VirtualLive.Console.MotionInputSelector>();\n"
        "var before = selector != null ? selector.CurrentInput : \"-\";\n"
        "if (button == null) return \"no-button \" + before;\n"
        "if (!button.enabledInHierarchy) return \"disabled \" + before;\n"
        "using (var e = UnityEngine.UIElements.NavigationSubmitEvent.GetPooled()) { e.target = button; button.SendEvent(e); }\n"
        "return \"pressed \" + (selector != null ? selector.CurrentInput : \"-\");\n"
    )


def cleanup_code(name, on):
    """에디터에서 클린업 칸의 단추를 누르는 C# 스크립트. 무대의 값이 이미 on이면 누르지 않는다.
    결과는 '상태 지금값' 한 줄(상태: pressed, already, no-console, no-stage, no-button, disabled; 값: true/false)."""
    button_name, prop, _, _ = CLEANUP_SWITCHES[name]
    want = "true" if on else "false"
    return (
        "var go = UnityEngine.GameObject.Find(\"" + CONSOLE_UI_OBJECT + "\");\n"
        "if (go == null) return \"no-console -\";\n"
        "var stage = UnityEngine.Object.FindFirstObjectByType<VirtualLive.Stage.StageBootstrap>();\n"
        "if (stage == null) return \"no-stage -\";\n"
        f"var before = stage.{prop};\n"
        f"if (before == {want}) return \"already \" + (before ? \"true\" : \"false\");\n"
        "var root = go.GetComponent<UnityEngine.UIElements.UIDocument>().rootVisualElement;\n"
        "var button = UnityEngine.UIElements.UQueryExtensions.Q<UnityEngine.UIElements.Button>(root, \""
        + button_name + "\");\n"
        "if (button == null) return \"no-button \" + (before ? \"true\" : \"false\");\n"
        "if (!button.enabledInHierarchy) return \"disabled \" + (before ? \"true\" : \"false\");\n"
        "using (var e = UnityEngine.UIElements.NavigationSubmitEvent.GetPooled()) { e.target = button; button.SendEvent(e); }\n"
        f"return \"pressed \" + (stage.{prop} ? \"true\" : \"false\");\n"
    )


def cleanup_state_code(name):
    """무대의 클린업 값 하나를 읽는 C# 스크립트. 결과는 true, false 또는 -(무대 없음)."""
    prop = CLEANUP_SWITCHES[name][1]
    return (
        "var stage = UnityEngine.Object.FindFirstObjectByType<VirtualLive.Stage.StageBootstrap>();\n"
        f"return stage == null ? \"-\" : (stage.{prop} ? \"true\" : \"false\");\n"
    )


CURRENT_SHOT_CODE = (
    "var stage = UnityEngine.Object.FindFirstObjectByType<VirtualLive.Stage.StageBootstrap>();\n"
    "if (stage == null || stage.Director == null) return \"none false\";\n"
    "return stage.Director.CurrentShot.ToString() + \" \" + (stage.CutsLocked ? \"true\" : \"false\");\n"
)

CURRENT_INPUT_CODE = (
    "var go = UnityEngine.GameObject.Find(\"" + CONSOLE_UI_OBJECT + "\");\n"
    "var selector = go != null ? go.GetComponentInParent<VirtualLive.Console.MotionInputSelector>() : null;\n"
    "return selector != null ? selector.CurrentInput : \"-\";\n"
)


def eval_text(result):
    """`unity command script eval --result-only`의 결과에서 돌려준 글을 꺼낸다."""
    if isinstance(result, str):
        return result.strip()
    if isinstance(result, dict):
        for key in ("result", "value", "returnValue", "output"):
            if key in result:
                return eval_text(result[key])
        data = result.get("data")
        if data is not None:
            return eval_text(data)
    return "" if result is None else str(result).strip()


def key_script(pid, key_code):
    """디렉터 앱(pid)을 앞으로 가져와 키 하나를 누르는 AppleScript. 앞에 오지 않으면 키를 보내지 않고 오류를 낸다."""
    return (
        'tell application "System Events"\n'
        f"  set p to first process whose unix id is {int(pid)}\n"
        "  set frontmost of p to true\n"
        "  repeat 40 times\n"
        "    if frontmost of p then exit repeat\n"
        "    delay 0.05\n"
        "  end repeat\n"
        '  if not (frontmost of p) then error "director app did not come to the front"\n'
        f"  key code {int(key_code)}\n"
        "end tell\n"
    )


class LiveControls:
    """run_demo의 데모(에디터 CLI, 송신기 결함 제어 포트, 디렉터 앱)에 동작을 넣는다."""

    def __init__(self, cli, control_ports, director_pid, run=subprocess.run, clock=time.monotonic,
                 sleep=time.sleep, send=send_fault, confirm_timeout=3.0):
        self.cli = cli
        self.control_ports = dict(control_ports)  # 입력 이름 → 결함 제어 포트(0이면 없음)
        self.director_pid = director_pid
        self._run = run
        self.clock = clock
        self.sleep = sleep
        self.send = send
        self.confirm_timeout = confirm_timeout
        self.keys_blocked = None  # 키 보내기가 권한 때문에 막혔으면 그 이유. 한 번 막히면 다시 시도하지 않는다

    def _eval(self, code):
        return eval_text(self.cli.command("script", "eval", "--code", code, timeout=30))

    def current_input(self):
        return self._eval(CURRENT_INPUT_CODE)

    def current_shot(self):
        """(오퍼레이터 무대의 지금 샷, 디렉터가 컷을 쥐었는지)."""
        parts = self._eval(CURRENT_SHOT_CODE).split()
        return (parts[0] if parts else "none"), (len(parts) > 1 and parts[1] == "true")

    def switch_input(self, name):
        state, _, now = self._eval(switch_input_code(name)).partition(" ")
        if state != "pressed":
            return False, f"콘솔 입력 버튼을 누르지 못했다({state}, 지금 입력 {now or '-'})"
        deadline = self.clock() + self.confirm_timeout
        while now != name and self.clock() < deadline:
            self.sleep(0.1)
            now = self.current_input()
        if now != name:
            return False, f"버튼을 눌렀지만 입력이 {now}에 머물렀다(포트를 열지 못했을 수 있다)"
        return True, f"콘솔 버튼 {INPUT_BUTTON_PREFIX}{name} → 지금 입력 {now}"

    def set_cleanup(self, name, on):
        """클린업 칸의 단추를 눌러 무대의 값을 on으로 맞춘다."""
        label = CLEANUP_SWITCHES[name][3]
        want = "true" if on else "false"
        state, _, now = self._eval(cleanup_code(name, on)).partition(" ")
        if state == "already":
            return True, f"{label}는 이미 {'켬' if on else '끔'}(누르지 않음)"
        if state != "pressed":
            return False, f"클린업 단추 {CLEANUP_SWITCHES[name][0]}를 누르지 못했다({state}, 지금 {now or '-'})"
        deadline = self.clock() + self.confirm_timeout
        while now != want and self.clock() < deadline:
            self.sleep(0.1)
            now = self._eval(cleanup_state_code(name))
        if now != want:
            return False, f"단추를 눌렀지만 {label}가 {now}에 머물렀다"
        return True, f"콘솔 단추 {CLEANUP_SWITCHES[name][0]} → {label} {'켬' if on else '끔'}"

    def set_fault(self, input_name, kind, on):
        port = self.control_ports.get(input_name, 0)
        if not port:
            return False, f"{input_name} 송신기에 결함 제어 포트가 없다"
        reply = self.send(port, kind, on)
        if reply is None:
            return False, f"127.0.0.1:{port}가 응답하지 않는다"
        if not fault_reply_ok(reply, kind, on):
            return False, f"127.0.0.1:{port} 응답: {reply}"
        return True, f"127.0.0.1:{port} 응답: {reply}"

    def press_director_key(self, shot):
        if self.director_pid is None:
            return False, "디렉터 앱이 없다"
        if self.keys_blocked:
            return False, f"키를 보낼 수 없다: {self.keys_blocked}"
        code = MAC_KEY_CODES[SHOTS.index(shot)]
        try:
            proc = self._run(["osascript", "-e", key_script(self.director_pid, code)],
                             capture_output=True, text=True, timeout=10)
        except (OSError, subprocess.TimeoutExpired) as e:
            return False, f"osascript 실패: {e}"
        if proc.returncode != 0:
            reason = (proc.stderr or proc.stdout or "").strip().splitlines()
            reason = reason[-1] if reason else f"종료 코드 {proc.returncode}"
            if "not allowed" in reason or "-1719" in reason or "-1743" in reason or "1002" in reason:
                self.keys_blocked = f"손쉬운 사용 또는 자동화 권한이 없다({reason})"
                return False, f"키를 보낼 수 없다: {self.keys_blocked}"
            return False, f"osascript 실패: {reason}"
        return True, f"디렉터 앱에 키 {SHOTS.index(shot) + 1}"

    def cut(self, shot):
        """디렉터 앱에 키를 보낸다. 오퍼레이터 무대에 닿았는지는 돌려준 confirm()으로 나중에 본다."""
        ok, detail = self.press_director_key(shot)
        if not ok:
            return False, detail
        pressed = self.clock()

        def confirm():
            seen, _ = self.current_shot()
            if seen == shot:
                return True, f"오퍼레이터 무대 {seen} ({self.clock() - pressed:.2f}초 안에 봄)"
            if self.clock() - pressed >= self.confirm_timeout:
                return False, f"{self.confirm_timeout:g}초 뒤에도 오퍼레이터 무대는 {seen}"
            return None

        return True, detail, confirm

    def cut_and_wait(self, shot):
        answer = self.cut(shot)
        if len(answer) < 3:
            return answer
        while True:
            result = answer[2]()
            if result is not None:
                return result[0], f"{answer[1]} → {result[1]}"
            self.sleep(0.1)

    def reset(self, script, out):
        """대본 시작 전: 결함을 모두 끄고, 대본이 건드리는 클린업 단추를 기본값으로, 디렉터가 첫 컷(Wide)을 쥐게 한다."""
        for name in script.fault_targets():
            for kind in FAULT_KINDS:
                ok, detail = self.set_fault(name, kind, False)
                if not ok:
                    out(f"준비: {name} 결함 {kind} 끄기 실패 · {detail}")
        touched = script.cleanup_switches()
        for name in [n for n in CLEANUP_SWITCHES if n in touched]:  # 메우기를 먼저 켠다(떨림 필터는 그 안에 있다)
            default = CLEANUP_SWITCHES[name][2]
            ok, detail = self.set_cleanup(name, default)
            if not ok:
                out(f"준비: 클린업 {CLEANUP_SWITCHES[name][3]} {'켜기' if default else '끄기'} 실패 · {detail}")
        if script.has_cuts:
            ok, detail = self.cut_and_wait(SHOTS[0])
            out(f"준비: 디렉터 컷 {SHOTS[0]} {'완료' if ok else '실패'} · {detail}")


# --- 단계 안내(이슈 #220) --------------------------------------------------------------------------------
#
# 안내 대본은 시연 대본과 같은 형식이다. 장면 하나가 단계 하나다: at은 시작 초, title은 운영자 콘솔에 보일
# "지금 할 동작"이다. screen(그 단계에서 무대에 보여야 할 것)과 human(자세한 설명)은 문서 표에만 쓴다. 동작은
# 0초의 입력 하나만 둔다(이 안내가 어느 입력을 위한 것인지). 전환, 결함, 컷은 --demo-script가 한다.
# run_demo.py --guide가 읽고, 운영자 콘솔의 안내 칸(GuideSection)을 `unity command script eval`로 켠다.

GUIDE_SECTION = "VirtualLive.Console.GuideSection"
GUIDE_STARTED = "started"


def check_guide(script):
    """안내 대본이면 그대로 돌려준다. 0초의 입력 말고 동작이 있으면 ScriptError."""
    extra = script.actions[1:]
    if extra:
        raise ScriptError(f"안내 대본에는 0초의 입력 하나만 둔다. {_seconds(extra[0].at)}초의 {extra[0].describe()}는 "
                          "--demo-script 대본에 둔다")
    return script


def load_guide(path, inputs=INPUT_NAMES):
    return check_guide(load(path, inputs))


def csharp_string(text):
    """C# 문자열 리터럴. ASCII 밖의 글자는 \\uXXXX로 써서 명령줄 인코딩에 기대지 않는다."""
    out = ['"']
    for ch in text:
        code = ord(ch)
        if ch in '"\\':
            out.append("\\" + ch)
        elif 0x20 <= code < 0x7F:
            out.append(ch)
        elif code <= 0xFFFF:
            out.append(f"\\u{code:04x}")
        else:
            out.append(f"\\U{code:08x}")
    out.append('"')
    return "".join(out)


def _float_literal(value):
    return f"{value:.3f}f"


def guide_begin_code(script, start_unix_ms):
    """에디터의 운영자 콘솔에서 안내 칸을 켜는 C# 스크립트. 결과는 'started' 또는 실패 이유 한 단어."""
    starts = ", ".join(_float_literal(s.at) for s in script.scenes)
    steps = ", ".join(csharp_string(s.title) for s in script.scenes)
    return (
        "var go = UnityEngine.GameObject.Find(\"" + CONSOLE_UI_OBJECT + "\");\n"
        "if (go == null) return \"no-console\";\n"
        "var console = go.GetComponentInParent<VirtualLive.Console.OperatorConsole>();\n"
        "var guide = console != null ? console.GetSection<" + GUIDE_SECTION + ">() : null;\n"
        "if (guide == null) return \"no-guide\";\n"
        f"var ok = guide.Begin(new float[] {{ {starts} }}, new string[] {{ {steps} }}, "
        f"{_float_literal(script.length)}, {int(start_unix_ms)}L);\n"
        "return ok ? \"" + GUIDE_STARTED + "\" : \"rejected\";\n"
    )


def next_step_note(script):
    """안내 단계 시작 줄에 붙일 다음 단계. 마지막 단계면 끝나는 초."""
    def note(scene):
        following = script.scenes[scene.index + 1] if scene.index + 1 < len(script.scenes) else None
        if following is None:
            return f" · 다음: 끝({_seconds(script.length)}초)"
        return f" · 다음({_seconds(following.at)}초): {following.title}"
    return note


def guide_steps(script):
    """Runner가 단계 시작만 기록하도록 동작을 뺀 대본."""
    scenes = [Scene(s.index, s.at, s.end, s.title, s.screen, s.human, []) for s in script.scenes]
    return Script(script.title, script.length, scenes)


def main(argv=None):
    parser = argparse.ArgumentParser(description="시연 대본을 읽어 장면 표나 시각 순서를 찍는다(진행은 run_demo.py --demo-script).")
    parser.add_argument("script", help="대본 JSON")
    parser.add_argument("--timeline", action="store_true", help="표 대신 동작을 시각 순서로 찍는다")
    args = parser.parse_args(argv)
    try:
        script = load(args.script)
    except ScriptError as e:
        print(f"대본 오류: {e}", file=sys.stderr)
        return 2
    if args.timeline:
        for action in script.actions:
            print(f"{action.at:6.2f}초  장면 {action.scene + 1}  {action.describe()}")
    else:
        print(scene_table(script))
    return 0


if __name__ == "__main__":
    sys.exit(main())
