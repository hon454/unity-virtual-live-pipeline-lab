"""시연 대본(이슈 #212): 대본 파싱, 시각 순서, 진행(가짜 시계), 제어 경로, run_demo --demo-script."""

import io
import json
import re
import socket
import tempfile
import threading
import time
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
from unittest import mock

import demo_script
import run_demo
import sender_control
from tests.test_run_demo import FakeCli, FakeClock

# main()까지 가는 테스트가 실제 결함 제어 포트(39601~)에 bind해 보지 않게 한다. 데모가 떠 있어도 깨지지 않는다
# (이슈 #253). 포트 확인 자체는 test_run_demo_ports가 임의의 빈 포트로 본다.
_PORT_CHECK = mock.patch.object(run_demo, "wait_ports_free", lambda ports, **kwargs: [])


def setUpModule():
    _PORT_CHECK.start()


def tearDownModule():
    _PORT_CHECK.stop()


ROOT = Path(run_demo.__file__).resolve().parent.parent
M4 = ROOT / "Tools" / "demo_scripts" / "m4.json"
M5 = ROOT / "Tools" / "demo_scripts" / "m5.json"
WEBCAM_GUIDE = ROOT / "Tools" / "demo_scripts" / "webcam-check.json"
GUIDE_SECTION_CS = ROOT / "Assets" / "VirtualLive" / "Console" / "GuideSection.cs"
GUIDE = ROOT / "Docs" / "Guides" / "demo-recording.md"


def minimal(**overrides):
    data = {
        "title": "t", "length": 10,
        "scenes": [
            {"at": 0, "title": "a", "screen": "s", "actions": [{"at": 0, "input": "bvh"}, {"at": 2, "cut": "TwoShot"}]},
            {"at": 5, "title": "b", "screen": "s", "human": "h",
             "actions": [{"at": 5, "input": "vmc"}, {"at": 6, "fault": "jitter", "on": True}]},
        ],
    }
    data.update(overrides)
    return data


class M4ScriptTests(unittest.TestCase):
    def setUp(self):
        self.script = demo_script.load(M4)

    def test_one_minute_and_scenes_in_order(self):
        self.assertEqual(self.script.length, 60)
        starts = [s.at for s in self.script.scenes]
        self.assertEqual(starts, sorted(starts))
        self.assertEqual(starts[0], 0)
        for scene in self.script.scenes:
            self.assertLess(scene.at, scene.end)
            for action in scene.actions:
                self.assertTrue(scene.at <= action.at < scene.end)

    def test_actions_in_time_order(self):
        times = [a.at for a in self.script.actions]
        self.assertEqual(times, sorted(times))

    def test_covers_the_roadmap_demo(self):
        # 녹화, Xsens MVN, 웹캠, VMC가 차례로 들어오고, 결함을 넣었다 빼고, 디렉터 컷이 있다(ROADMAP "시연 영상")
        self.assertEqual(self.script.inputs, ["bvh", "mvn", "webcam", "vmc"])
        faults = [a for a in self.script.actions if a.kind == "fault"]
        for kind in demo_script.FAULT_KINDS:
            states = [a.on for a in faults if a.value == kind]
            self.assertEqual(states, [True, False], kind)
        last = self.script.scenes[-1]
        self.assertTrue(last.actions and all(a.kind == "cut" for a in last.actions))
        self.assertGreaterEqual(len({a.value for a in self.script.actions if a.kind == "cut"}), 3)

    def test_webcam_scene_asks_the_human(self):
        webcam = [s for s in self.script.scenes if any(a.value == "webcam" for a in s.actions)]
        self.assertEqual(len(webcam), 1)
        self.assertTrue(webcam[0].human)

    def test_faults_end_off(self):
        state = {}
        for action in self.script.actions:
            if action.kind == "fault":
                state[action.value] = action.on
        self.assertFalse(any(state.values()))

    def test_guide_table_matches_the_script(self):
        # 녹화 안내 문서의 장면 표는 대본에서 만든 표와 같다(python3 Tools/demo_script.py Tools/demo_scripts/m4.json)
        self.assertIn(demo_script.scene_table(self.script), GUIDE.read_text(encoding="utf-8"))


class M5ScriptTests(unittest.TestCase):
    """M5 종합 시연(이슈 #259): ROADMAP "시연 영상"과 M1~M5를 2~3분에 담는다."""

    def setUp(self):
        self.script = demo_script.load(M5)

    def test_two_to_three_minutes(self):
        self.assertGreaterEqual(self.script.length, 120)
        self.assertLessEqual(self.script.length, 180)

    def test_four_inputs_and_back_to_the_recording(self):
        self.assertEqual(self.script.inputs, ["bvh", "mvn", "vmc", "webcam"])
        switches = [a.value for a in self.script.actions if a.kind == "input"]
        self.assertEqual(switches[-1], "bvh")  # 결함은 녹화 안무에 건다

    def test_each_fault_goes_on_and_off_on_a_sender(self):
        faults = [a for a in self.script.actions if a.kind == "fault"]
        for kind in demo_script.FAULT_KINDS:
            self.assertEqual([a.on for a in faults if a.value == kind], [True, False], kind)
        self.assertTrue(all(a.target == "bvh" for a in faults))

    def test_cleanup_before_and_after_while_the_fault_is_on(self):
        # 결함이 켜진 동안 그 결함을 다루는 클린업을 끈 채로 보이다가 켠다(클린업 전후)
        pairs = {"dropout": "clean", "occlusion": "clean", "jitter": "smooth"}
        actions = self.script.actions
        for fault, switch in pairs.items():
            on = next(a.at for a in actions if a.kind == "fault" and a.value == fault and a.on)
            off = next(a.at for a in actions if a.kind == "fault" and a.value == fault and not a.on)
            states = [(a.at, a.on) for a in actions if a.kind == "cleanup" and a.value == switch]
            self.assertTrue(any(at <= on and not state for at, state in states), fault)
            self.assertTrue(any(on < at < off and state for at, state in states), fault)

    def test_everything_ends_as_the_stage_default(self):
        faults, cleanup = {}, {}
        for action in self.script.actions:
            if action.kind == "fault":
                faults[action.value] = action.on
            elif action.kind == "cleanup":
                cleanup[action.value] = action.on
        self.assertFalse(any(faults.values()))
        for name, on in cleanup.items():
            self.assertEqual(on, demo_script.CLEANUP_SWITCHES[name][2], name)
        self.assertIn("standby", cleanup)

    def test_ends_with_the_remote_director(self):
        last = self.script.scenes[-1]
        self.assertTrue(last.actions and all(a.kind == "cut" for a in last.actions))
        self.assertEqual({a.value for a in last.actions}, set(demo_script.SHOTS))
        self.assertGreaterEqual(last.end - last.at, 20)

    def test_only_the_webcam_scene_asks_the_human(self):
        asks = [s for s in self.script.scenes if s.human]
        self.assertEqual(len(asks), 1)
        self.assertTrue(any(a.value == "webcam" for a in asks[0].actions))
        self.assertIn("--webcam-video", asks[0].human)

    def test_dry_run_reaches_the_end(self):
        # 가짜 시계와 가짜 제어로 대본을 끝까지 돈다(Unity 없이 하는 드라이런)
        clock = FakeClock()
        controls = FakeControls(clock)
        lines = []
        runner = demo_script.Runner(self.script, controls, lines.append, clock=clock, sleep=clock.sleep)
        self.assertEqual(runner.run(), 0)
        self.assertEqual(len(controls.calls), len(self.script.actions))
        self.assertIn(("cleanup", "clean", False), [c[1:] for c in controls.calls])
        self.assertIn("대본 끝: 동작 30개, 실패 0개", lines[-1])

    def test_guide_table_matches_the_script(self):
        # 녹화 안내 문서의 장면 표는 대본에서 만든 표와 같다(python3 Tools/demo_script.py Tools/demo_scripts/m5.json)
        self.assertIn(demo_script.scene_table(self.script), GUIDE.read_text(encoding="utf-8"))


class ParseTests(unittest.TestCase):
    def test_cleanup_actions(self):
        data = minimal()
        data["scenes"][1]["actions"] += [{"at": 7, "cleanup": "clean", "on": False},
                                         {"at": 8, "cleanup": "clean", "on": True},
                                         {"at": 9, "cleanup": "smooth", "on": False}]
        script = demo_script.parse(data)
        self.assertEqual(script.cleanup_switches(), ["clean", "smooth"])
        self.assertEqual(script.actions[-3].describe(), "클린업 메우기 끔")
        for bad, message in (({"cleanup": "wash", "on": True}, "모르는 클린업 단추"),
                             ({"cleanup": "clean"}, "on"),
                             ({"cleanup": "clean", "on": True, "cut": "Wide"}, "하나만")):
            data = minimal()
            data["scenes"][1]["actions"].append(dict(bad, at=7))
            with self.assertRaisesRegex(demo_script.ScriptError, message):
                demo_script.parse(data)

    def test_smooth_needs_clean_on(self):
        data = minimal()
        data["scenes"][1]["actions"] += [{"at": 7, "cleanup": "clean", "on": False},
                                         {"at": 8, "cleanup": "smooth", "on": True}]
        with self.assertRaisesRegex(demo_script.ScriptError, "떨림 필터"):
            demo_script.parse(data)

    def test_minimal(self):
        script = demo_script.parse(minimal())
        self.assertEqual(script.inputs, ["bvh", "vmc"])
        self.assertEqual([s.end for s in script.scenes], [5, 10])
        self.assertEqual(script.actions[-1].target, "vmc")
        self.assertTrue(script.has_cuts)
        self.assertEqual(script.fault_targets(), ["vmc"])

    def assert_error(self, data, pattern):
        with self.assertRaisesRegex(demo_script.ScriptError, pattern):
            demo_script.parse(data)

    def test_first_scene_starts_at_zero(self):
        data = minimal()
        data["scenes"][0]["at"] = 1
        data["scenes"][0]["actions"][0]["at"] = 1
        self.assert_error(data, "0초에서 시작")

    def test_scenes_must_increase(self):
        data = minimal()
        data["scenes"][1]["at"] = 0
        self.assert_error(data, "늦어야")

    def test_last_scene_inside_length(self):
        self.assert_error(minimal(length=5), "길이")

    def test_action_outside_its_scene(self):
        data = minimal()
        data["scenes"][0]["actions"][1]["at"] = 5
        self.assert_error(data, "밖이다")

    def test_actions_out_of_order(self):
        data = minimal()
        data["scenes"][1]["actions"] = [{"at": 6, "input": "vmc"}, {"at": 5, "cut": "Wide"}]
        self.assert_error(data, "이르다")

    def test_first_action_is_an_input_at_zero(self):
        data = minimal()
        data["scenes"][0]["actions"] = [{"at": 0, "cut": "Wide"}]
        self.assert_error(data, "첫 동작")
        data["scenes"][0]["actions"] = []
        self.assert_error(data, "첫 동작")

    def test_unknown_names(self):
        for action, pattern in (({"at": 6, "input": "kinect"}, "모르는 입력"),
                                ({"at": 6, "cut": "Close"}, "모르는 샷"),
                                ({"at": 6, "fault": "noise", "on": True}, "모르는 결함"),
                                ({"at": 6, "fault": "jitter"}, "on"),
                                ({"at": 6, "fault": "jitter", "on": 1}, "on"),
                                ({"at": 6, "cut": "Wide", "input": "bvh"}, "하나만"),
                                ({"at": -1, "cut": "Wide"}, "0 이상")):
            data = minimal()
            data["scenes"][1]["actions"] = [action]
            self.assert_error(data, pattern)

    def test_fault_on_the_tracker_is_an_error(self):
        data = minimal()
        data["scenes"][1]["actions"] = [{"at": 5, "input": "webcam"}, {"at": 6, "fault": "dropout", "on": True}]
        self.assert_error(data, "결함 제어가 없다")

    def test_titles_required(self):
        data = minimal()
        del data["scenes"][1]["screen"]
        self.assert_error(data, "screen")

    def test_load_errors(self):
        with tempfile.TemporaryDirectory() as tmp:
            bad = Path(tmp) / "bad.json"
            bad.write_text("{", encoding="utf-8")
            with self.assertRaisesRegex(demo_script.ScriptError, "JSON"):
                demo_script.load(bad)
            with self.assertRaisesRegex(demo_script.ScriptError, "읽지 못했다"):
                demo_script.load(Path(tmp) / "none.json")

    def test_main_prints_table_and_timeline(self):
        out = io.StringIO()
        with redirect_stdout(out):
            self.assertEqual(demo_script.main([str(M4)]), 0)
        self.assertIn("| 장면 | 초 |", out.getvalue())
        out = io.StringIO()
        with redirect_stdout(out):
            self.assertEqual(demo_script.main([str(M4), "--timeline"]), 0)
        lines = out.getvalue().splitlines()
        self.assertEqual(len(lines), len(demo_script.load(M4).actions))
        times = [float(line.split("초")[0]) for line in lines]
        self.assertEqual(times, sorted(times))


class FakeControls:
    def __init__(self, clock, fail=()):
        self.clock = clock
        self.calls = []
        self.fail = set(fail)

    def _record(self, *call):
        self.calls.append((round(self.clock(), 3),) + call)
        return call[0] not in self.fail, "ok"

    def switch_input(self, name):
        return self._record("input", name)

    def set_fault(self, target, kind, on):
        return self._record("fault", target, kind, on)

    def cut(self, shot):
        return self._record("cut", shot)

    def set_cleanup(self, name, on):
        return self._record("cleanup", name, on)


class RunnerTests(unittest.TestCase):
    def run_script(self, script, **kwargs):
        clock = FakeClock()
        controls = FakeControls(clock, kwargs.pop("fail", ()))
        lines = []
        runner = demo_script.Runner(script, controls, lines.append, clock=clock, sleep=clock.sleep, **kwargs)
        return runner, controls, lines, clock

    def test_actions_at_their_times_in_order(self):
        script = demo_script.load(M4)
        runner, controls, lines, clock = self.run_script(script)
        self.assertEqual(runner.run(), 0)
        start = controls.calls[0][0]
        planned = [a.at for a in script.actions]
        actual = [round(c[0] - start, 3) for c in controls.calls]
        self.assertEqual(len(actual), len(planned))
        for want, got in zip(planned, actual):
            self.assertGreaterEqual(got, want)
            self.assertLess(got - want, 0.11)
        self.assertGreaterEqual(clock() - start, script.length)
        self.assertIn("대본 끝", lines[-1])
        scene_lines = [line for line in lines if "] 장면 " in line]
        self.assertEqual(len(scene_lines), len(script.scenes))

    def test_slow_confirmations_and_checks_do_not_delay_actions(self):
        script = demo_script.load(M4)
        clock = FakeClock()
        controls = FakeControls(clock)
        confirms = []

        def cut(shot):
            controls._record("cut", shot)
            polls = iter([None, None, (True, "봄")])

            def confirm():
                clock.sleep(0.4)  # 에디터에 묻는 데 걸리는 시간
                confirms.append(clock())
                return next(polls)
            return True, "키", confirm

        controls.cut = cut

        def check():
            clock.sleep(0.6)
            return None

        lines = []
        runner = demo_script.Runner(script, controls, lines.append, clock=clock, sleep=clock.sleep, check=check)
        self.assertEqual(runner.run(), 0)
        start = controls.calls[0][0]
        for action, call in zip(script.actions, controls.calls):
            self.assertLess(call[0] - start - action.at, 0.11, action.describe())
        self.assertTrue(confirms)
        self.assertEqual(sum(1 for line in lines if "확인 디렉터 컷" in line),
                         sum(1 for a in script.actions if a.kind == "cut"))

    def test_skipped_input_is_announced_not_switched(self):
        script = demo_script.load(M4)
        runner, controls, lines, _ = self.run_script(script, skip={"webcam"})
        self.assertEqual(runner.run(), 0)
        self.assertNotIn("webcam", [c[2] for c in controls.calls if c[1] == "input"])
        self.assertTrue(any("입력 webcam: 알림" in line for line in lines))

    def test_failures_counted_and_script_goes_on(self):
        script = demo_script.parse(minimal())
        runner, controls, lines, _ = self.run_script(script, fail={"cut"})
        self.assertEqual(runner.run(), 1)
        self.assertEqual([c[1] for c in controls.calls], ["input", "cut", "input", "fault"])
        self.assertTrue(any("디렉터 컷 TwoShot" in line and "실패" in line for line in lines))

    def test_exception_in_an_action_is_a_failure(self):
        script = demo_script.parse(minimal())
        clock = FakeClock()
        controls = FakeControls(clock)
        controls.cut = mock.Mock(side_effect=RuntimeError("boom"))
        lines = []
        runner = demo_script.Runner(script, controls, lines.append, clock=clock, sleep=clock.sleep)
        self.assertEqual(runner.run(), 1)
        self.assertTrue(any("boom" in line for line in lines))

    def test_check_stops_the_script(self):
        script = demo_script.parse(minimal())
        clock = FakeClock()
        start = clock()
        reasons = iter([None, None, None, "송신기가 끝났다"] + [None] * 1000)
        controls = FakeControls(clock)
        runner = demo_script.Runner(script, controls, lambda _: None, clock=clock, sleep=clock.sleep,
                                    check=lambda: next(reasons))
        with self.assertRaisesRegex(demo_script.Stopped, "송신기"):
            runner.run()
        self.assertLess(clock() - start, script.length)


class ControlPathTests(unittest.TestCase):
    def test_shots_and_keys_match_camera_section(self):
        source = (ROOT / "Assets/VirtualLive/Console/CameraSection.cs").read_text(encoding="utf-8")
        shots = ", ".join(f"StageShot.{s}" for s in demo_script.SHOTS)
        self.assertIn(f"Shots = {{ {shots} }}", source)
        self.assertIn("TopRowKeys = { Key.Digit1, Key.Digit2, Key.Digit3 }", source)
        self.assertEqual(demo_script.MAC_KEY_CODES, (18, 19, 20))  # kVK_ANSI_1, 2, 3

    def test_names_match_the_console_and_launcher(self):
        self.assertEqual(set(demo_script.INPUT_NAMES), set(run_demo.INPUTS))
        self.assertEqual({n for n, k in run_demo.INPUTS.items() if k.tracker}, set(demo_script.TRACKER_INPUTS))
        source = (ROOT / "Assets/VirtualLive/Console/SourceSection.cs").read_text(encoding="utf-8")
        self.assertIn(f'button.name = "{demo_script.INPUT_BUTTON_PREFIX}" + name;', source)
        console = (ROOT / "Assets/VirtualLive/Console/OperatorConsole.cs").read_text(encoding="utf-8")
        self.assertIn(f'new GameObject("{demo_script.CONSOLE_UI_OBJECT}")', console)
        role = (ROOT / "Assets/VirtualLive/Network.Fusion/RoleSession.cs").read_text(encoding="utf-8")
        self.assertIn(demo_script.DIRECTOR_HOLDS_CUTS.split("] ", 1)[1], role)
        selector = (ROOT / "Assets/VirtualLive/Console/MotionInputSelector.cs").read_text(encoding="utf-8")
        self.assertIn(demo_script.INPUT_SWITCHED.split("] ", 1)[1], selector)

    def test_cleanup_names_match_the_console_and_stage(self):
        section = (ROOT / "Assets/VirtualLive/Console/CleanupSection.cs").read_text(encoding="utf-8")
        stage = (ROOT / "Assets/VirtualLive/Stage/StageBootstrap.cs").read_text(encoding="utf-8")
        for button, prop, default, label in demo_script.CLEANUP_SWITCHES.values():
            self.assertIn(f'.name = "{button}";', section)
            self.assertIn(f'AddButton(', section)
            self.assertIn(f'"{label}"', section)
            self.assertIn(f"public bool {prop}", stage)
        for field, default in (("cleanMotion", True), ("smoothMotion", True), ("lockFeet", True)):
            self.assertIn(f"bool {field} = {'true' if default else 'false'};", stage)
        self.assertIn("bool _standbyPose;", stage)  # 대기 자세는 기본 끔

    def test_set_cleanup_presses_the_button_once(self):
        cli = mock.Mock()
        cli.command.side_effect = ["pressed false"]
        controls = demo_script.LiveControls(cli, {}, None)
        ok, detail = controls.set_cleanup("clean", False)
        self.assertTrue(ok, detail)
        code = cli.command.call_args[0][3]
        self.assertIn('"clean-motion"', code)
        self.assertIn("stage.CleanMotion", code)
        self.assertIn("NavigationSubmitEvent", code)
        self.assertLess(code.index('return "already'), code.index("SendEvent"))  # 이미 그 값이면 누르지 않는다
        cli.command.side_effect = ["already true"]
        ok, detail = controls.set_cleanup("smooth", True)
        self.assertTrue(ok)
        self.assertIn("누르지 않음", detail)

    def test_set_cleanup_waits_then_fails(self):
        clock = FakeClock()
        cli = mock.Mock()
        cli.command.side_effect = ["pressed true"] + ["true"] * 100
        controls = demo_script.LiveControls(cli, {}, None, clock=clock, sleep=clock.sleep)
        self.assertFalse(controls.set_cleanup("standby", False)[0])
        cli.command.side_effect = ["disabled true"]
        ok, detail = controls.set_cleanup("smooth", False)
        self.assertFalse(ok)
        self.assertIn("disabled", detail)

    def test_reset_puts_touched_cleanup_back_to_defaults_clean_first(self):
        data = minimal()
        data["scenes"][1]["actions"] += [{"at": 7, "cleanup": "smooth", "on": False},
                                         {"at": 8, "cleanup": "standby", "on": True},
                                         {"at": 9, "cleanup": "clean", "on": False}]
        script = demo_script.parse(data)
        controls = demo_script.LiveControls(mock.Mock(), {"vmc": 39602}, None, send=lambda *a: None)
        calls = []
        controls.set_cleanup = lambda name, on: calls.append((name, on)) or (True, "ok")
        controls.reset(script, lambda line: None)
        self.assertEqual(calls, [("clean", True), ("smooth", True), ("standby", False)])

    def test_fault_round_trip_with_a_real_control_server(self):
        class Stage:
            def __init__(self, kind):
                self.kind = kind
                self.enabled = False

        switch = sender_control.FaultSwitch([Stage(k) for k in sender_control.KINDS])
        server = sender_control.ControlServer(switch, 0)
        self.addCleanup(server.close)
        port = server.address[1]

        # 송신기처럼 프레임마다 poll한다
        stop = threading.Event()

        def serve():
            while not stop.is_set():
                server.poll(1)
                time.sleep(0.005)

        thread = threading.Thread(target=serve, daemon=True)
        thread.start()
        self.addCleanup(thread.join)
        self.addCleanup(stop.set)
        send = demo_script.send_fault
        controls = demo_script.LiveControls(FakeCli(), {"bvh": port}, None, send=send)
        ok, detail = controls.set_fault("bvh", "dropout", True)
        self.assertTrue(ok, detail)
        self.assertTrue(switch.enabled("dropout"))
        ok, detail = controls.set_fault("bvh", "dropout", False)
        self.assertTrue(ok, detail)
        self.assertFalse(switch.enabled("dropout"))

    def test_fault_without_reply_or_port(self):
        controls = demo_script.LiveControls(FakeCli(), {"bvh": 39999, "webcam": 0}, None, send=lambda *a: None)
        self.assertFalse(controls.set_fault("bvh", "jitter", True)[0])
        self.assertFalse(controls.set_fault("webcam", "jitter", True)[0])
        controls.send = lambda *a: "vlfc1 state dropout=0 occlusion=0 jitter=0 seq=1"
        self.assertFalse(controls.set_fault("bvh", "jitter", True)[0])
        self.assertTrue(demo_script.fault_reply_ok("vlfc1 state dropout=0 occlusion=0 jitter=1 seq=1", "jitter", True))

    def test_switch_input_presses_the_console_button(self):
        cli = mock.Mock()
        cli.command.side_effect = ["pressed vmc"]
        controls = demo_script.LiveControls(cli, {}, None)
        ok, detail = controls.switch_input("vmc")
        self.assertTrue(ok, detail)
        args = cli.command.call_args[0]
        self.assertEqual(args[:3], ("script", "eval", "--code"))
        self.assertIn('"input-vmc"', args[3])
        self.assertIn("NavigationSubmitEvent", args[3])

    def test_switch_input_waits_then_fails_when_input_stays(self):
        clock = FakeClock()
        cli = mock.Mock()
        cli.command.side_effect = ["pressed bvh"] + ["bvh"] * 100
        controls = demo_script.LiveControls(cli, {}, None, clock=clock, sleep=clock.sleep)
        ok, detail = controls.switch_input("vmc")
        self.assertFalse(ok)
        self.assertIn("bvh", detail)
        cli.command.side_effect = ["disabled bvh"]
        self.assertFalse(controls.switch_input("vmc")[0])

    def test_eval_text(self):
        self.assertEqual(demo_script.eval_text(" a b "), "a b")
        self.assertEqual(demo_script.eval_text({"result": "x"}), "x")
        self.assertEqual(demo_script.eval_text(None), "")

    def test_key_script_guards_the_front_app(self):
        text = demo_script.key_script(1234, 19)
        self.assertIn("unix id is 1234", text)
        self.assertIn("key code 19", text)
        # 앞에 왔는지 본 뒤에만 키를 보낸다
        self.assertLess(text.index("if not (frontmost of p) then error"), text.index("key code 19"))

    def test_cut_presses_the_key_and_confirms_on_the_operator_later(self):
        clock = FakeClock()
        run = mock.Mock(return_value=mock.Mock(returncode=0, stdout="", stderr=""))
        cli = mock.Mock()
        cli.command.side_effect = ["Wide true", "LowAngle true"]
        controls = demo_script.LiveControls(cli, {}, 42, run=run, clock=clock, sleep=clock.sleep)
        ok, detail, confirm = controls.cut("LowAngle")
        self.assertTrue(ok, detail)
        self.assertEqual(run.call_args[0][0][0], "osascript")
        self.assertIn("key code 20", run.call_args[0][0][2])
        cli.command.assert_not_called()  # 확인은 Runner가 틈이 날 때 부른다
        self.assertIsNone(confirm())
        self.assertTrue(confirm()[0])

    def test_cut_confirm_gives_up_after_the_timeout(self):
        clock = FakeClock()
        run = mock.Mock(return_value=mock.Mock(returncode=0, stdout="", stderr=""))
        cli = mock.Mock()
        cli.command.return_value = "Wide true"
        controls = demo_script.LiveControls(cli, {}, 42, run=run, clock=clock, sleep=clock.sleep)
        ok, detail = controls.cut_and_wait("TwoShot")
        self.assertFalse(ok)
        self.assertIn("Wide", detail)

    def test_cut_without_permission_stops_trying_keys(self):
        run = mock.Mock(return_value=mock.Mock(
            returncode=1, stdout="", stderr="execution error: osascript is not allowed to send keystrokes. (1002)"))
        controls = demo_script.LiveControls(mock.Mock(), {}, 42, run=run)
        ok, detail = controls.cut("Wide")
        self.assertFalse(ok)
        self.assertIn("권한", detail)
        controls.cut("TwoShot")
        self.assertEqual(run.call_count, 1)

    def test_cut_without_director(self):
        controls = demo_script.LiveControls(mock.Mock(), {}, None)
        self.assertFalse(controls.cut("Wide")[0])


class RunDemoOptionTests(unittest.TestCase):
    def call(self, *argv):
        err = io.StringIO()
        with redirect_stderr(err), redirect_stdout(io.StringIO()):
            code = run_demo.main(list(argv))
        return code, err.getvalue()

    def test_needs_role_session(self):
        code, err = self.call("--demo-script", str(M4))
        self.assertEqual(code, 2)
        self.assertIn("--role-session", err)

    def test_script_decides_inputs_and_length(self):
        for extra in (["--inputs", "bvh,vmc"], ["--input", "mvn"], ["--duration", "30"]):
            code, err = self.call("--role-session", "--demo-script", str(M4), *extra)
            self.assertEqual(code, 2, extra)
            self.assertIn("대본이 정한다", err)

    def test_skip_webcam_needs_a_script(self):
        code, err = self.call("--skip-webcam")
        self.assertEqual(code, 2)

    def test_bad_script(self):
        with tempfile.TemporaryDirectory() as tmp:
            bad = Path(tmp) / "bad.json"
            bad.write_text(json.dumps(minimal(length=1)), encoding="utf-8")
            code, err = self.call("--role-session", "--demo-script", str(bad))
        self.assertEqual(code, 2)
        self.assertIn("대본 오류", err)

    def test_webcam_skipped_without_tracker_and_inputs_follow_the_script(self):
        captured = {}

        def fake_demo(*args, **kwargs):
            captured["kind"] = kwargs["input_kind"].name
            captured["extra"] = [f.kind.name for f in kwargs["extra_inputs"]]
            raise SystemExit(0)

        out = io.StringIO()
        with mock.patch.object(run_demo, "missing_prerequisites",
                               side_effect=lambda root, clip, kind=None: [("웹캠 추적기 가상 환경", "x")]
                               if kind is not None and kind.tracker else []), \
                mock.patch.object(run_demo, "missing_director_build", return_value=None), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo, "Demo", side_effect=fake_demo), \
                redirect_stdout(out), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            run_demo.main(["--role-session", "--demo-script", str(M4)])
        self.assertEqual(captured["kind"], "bvh")
        self.assertEqual(captured["extra"], ["mvn", "vmc"])
        self.assertIn("webcam 장면을 건너뛴다", out.getvalue())


    def test_m5_with_webcam_video_launches_every_input(self):
        # M5 대본을 실행기까지 거쳐 본다(Unity 없이): 네 입력이 모두 뜨고 추적기는 영상을 받는다
        captured = {}

        def fake_demo(*args, **kwargs):
            captured["kind"] = kwargs["input_kind"].name
            captured["extra"] = [f.kind.name for f in kwargs["extra_inputs"]]
            captured["video"] = kwargs["webcam_video"]
            raise SystemExit(0)

        with tempfile.TemporaryDirectory() as tmp:
            video = Path(tmp) / "webcam-source.mp4"
            video.write_bytes(b"x")
            with mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                    mock.patch.object(run_demo, "missing_director_build", return_value=None), \
                    mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                    mock.patch.object(run_demo, "Demo", side_effect=fake_demo), \
                    redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                run_demo.main(["--role-session", "--demo-script", str(M5), "--webcam-video", str(video)])
            code, err = self.call("--role-session", "--demo-script", str(M5), "--webcam-video", str(video),
                                  "--skip-webcam")
        self.assertEqual(captured, {"kind": "bvh", "extra": ["mvn", "vmc", "webcam"], "video": str(video)})
        self.assertEqual(code, 2)
        self.assertIn("함께 주지 않는다", err)


class DemoRunScriptTests(unittest.TestCase):
    def make_demo(self, cli):
        clock = FakeClock()
        lines = []
        logs = Path(tempfile.mkdtemp()) / "Logs"
        demo = run_demo.Demo(cli, "/work/project", ROOT / "x.bvh", 39600, False, out=lines.append, clock=clock,
                             sleep=clock.sleep, request_path=logs / "demo-input.json", role_session="s",
                             role_request_path=logs / "demo-role.json")
        return demo, lines, clock, logs

    def test_waits_for_director_resets_counts_down_and_logs(self):
        holds = {"message": "[RoleSession] the director holds the camera cuts in 's'"}
        cli = FakeCli(play_mode="playing", console=[[], [holds]])
        demo, lines, clock, logs = self.make_demo(cli)
        script = demo_script.parse(minimal())
        controls = FakeControls(clock)
        controls.reset = mock.Mock()
        failed = demo.run_script(script, 0, None, lead=3, tail=1, controls=controls, log_path=logs / "demo-script.log")
        self.assertEqual(failed, 0)
        controls.reset.assert_called_once()
        self.assertEqual(demo.stop_reason, "대본이 끝났다")
        text = (logs / "demo-script.log").read_text(encoding="utf-8")
        self.assertIn("director holds the camera cuts", text)
        self.assertIn("  3…", text)
        self.assertIn("대본 끝", text)
        self.assertLess(text.index("director holds"), text.index("대본 시작"))

    def test_play_stopped_mid_script(self):
        cli = FakeCli(play_mode="playing", console=[[{"message": demo_script.DIRECTOR_HOLDS_CUTS}]])
        demo, lines, clock, logs = self.make_demo(cli)
        script = demo_script.parse(minimal())
        controls = FakeControls(clock)
        controls.reset = mock.Mock()
        original = controls.cut

        def cut_then_stop(shot):
            cli.play_mode = "stopped"
            return original(shot)

        controls.cut = cut_then_stop
        failed = demo.run_script(script, 0, None, lead=0, tail=0, controls=controls, log_path=logs / "l.log")
        self.assertIsNone(failed)
        self.assertEqual(demo.stop_reason, "에디터에서 Play가 꺼졌다")


# --- 단계 안내(이슈 #220) -----------------------------------------------------------------------------------


class GuideScriptTests(unittest.TestCase):
    def setUp(self):
        self.guide = demo_script.load_guide(WEBCAM_GUIDE)

    def test_webcam_check_steps(self):
        # 이슈 #220의 순서: 0 팔 내리고 서기, 15 두 팔, 35 한 팔 화면 밖, 50 다시 들기, 60 얼굴 가리기, 75 자리 비우기, 85 가장자리
        self.assertEqual(self.guide.inputs, ["webcam"])
        self.assertEqual([s.at for s in self.guide.scenes], [0, 15, 35, 50, 60, 75, 85])
        self.assertEqual(self.guide.length, 90)
        for scene in self.guide.scenes:
            self.assertTrue(scene.title and scene.screen and scene.human, scene.index)

    def test_guide_table_in_the_recording_guide(self):
        # 녹화 안내 문서의 웹캠 확인 표는 대본에서 만든 표와 같다(python3 Tools/demo_script.py Tools/demo_scripts/webcam-check.json)
        self.assertIn(demo_script.scene_table(self.guide), GUIDE.read_text(encoding="utf-8"))

    def test_only_the_start_input(self):
        with self.assertRaisesRegex(demo_script.ScriptError, "0초의 입력 하나만"):
            demo_script.load_guide(M4)
        data = json.loads(WEBCAM_GUIDE.read_text(encoding="utf-8"))
        data["scenes"][1]["actions"] = [{"at": 15, "input": "bvh"}]
        with self.assertRaisesRegex(demo_script.ScriptError, "15초의 입력 bvh"):
            demo_script.check_guide(demo_script.parse(data))

    def test_csharp_string(self):
        self.assertEqual(demo_script.csharp_string('a"b\\c'), '"a\\"b\\\\c"')
        self.assertEqual(demo_script.csharp_string("팔 A"), '"\\ud314 A"')
        self.assertEqual(demo_script.csharp_string("\n"), '"\\u000a"')

    def test_begin_code_matches_the_console(self):
        code = demo_script.guide_begin_code(self.guide, 1_800_000_000_123)
        self.assertIn("GetSection<VirtualLive.Console.GuideSection>()", code)
        self.assertIn("new float[] { 0.000f, 15.000f, 35.000f, 50.000f, 60.000f, 75.000f, 85.000f }", code)
        self.assertIn(", 90.000f, 1800000000123L);", code)
        self.assertIn(demo_script.csharp_string(self.guide.scenes[1].title), code)
        self.assertTrue(code.isascii())
        cs = GUIDE_SECTION_CS.read_text(encoding="utf-8")
        self.assertIn("namespace VirtualLive.Console", cs)
        self.assertIn("public sealed class GuideSection : ConsoleSection", cs)
        self.assertIn("public bool Begin(float[] starts, string[] steps, float length, long startUnixMs)", cs)

    def test_guide_steps_drop_the_input(self):
        steps = demo_script.guide_steps(self.guide)
        self.assertEqual(steps.actions, [])
        self.assertEqual([s.title for s in steps.scenes], [s.title for s in self.guide.scenes])


class GuideOptionTests(unittest.TestCase):
    def call(self, *argv):
        err = io.StringIO()
        with redirect_stderr(err), redirect_stdout(io.StringIO()):
            code = run_demo.main(list(argv))
        return code, err.getvalue()

    def test_conflicting_options(self):
        for extra, message in ((["--demo-script", str(M4)], "함께 주지 않는다"),
                               (["--duration", "30"], "안내 대본이 정한다"),
                               (["--inputs", "webcam,bvh"], "안내 대본이 정한다"),
                               (["--input", "bvh"], "webcam 입력용"),
                               (["--demo-lead", "-1"], "0 이상")):
            code, err = self.call("--guide", str(WEBCAM_GUIDE), *extra)
            self.assertEqual(code, 2, extra)
            self.assertIn(message, err, extra)

    def test_bad_guide(self):
        code, err = self.call("--guide", str(M4))
        self.assertEqual(code, 2)
        self.assertIn("안내 대본 오류", err)

    def test_skip_webcam_still_needs_a_script_or_guide(self):
        code, err = self.call("--input", "webcam", "--skip-webcam")
        self.assertEqual(code, 2)
        self.assertIn("--guide", err)

    def launch(self, *argv, missing=()):
        captured = {}

        def fake_demo(*args, **kwargs):
            captured.update(kwargs)
            raise SystemExit(0)

        calls = []

        def prerequisites(root, clip, kind=None, with_tracker=True):
            calls.append((kind.name if kind else None, with_tracker))
            return list(missing) if with_tracker and kind is not None and kind.tracker else []

        with mock.patch.object(run_demo, "missing_prerequisites", side_effect=prerequisites), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo, "Demo", side_effect=fake_demo), \
                redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            run_demo.main(list(argv))
        return captured, calls

    def test_guide_picks_the_input(self):
        for argv in (["--guide", str(WEBCAM_GUIDE)], ["--input", "webcam", "--guide", str(WEBCAM_GUIDE)]):
            captured, calls = self.launch(*argv)
            self.assertEqual(captured["input_kind"].name, "webcam", argv)
            self.assertEqual(captured["extra_inputs"], [])
            self.assertFalse(captured["skip_tracker"])
            self.assertEqual(calls, [("webcam", True)])

    def test_skip_webcam_with_guide_does_not_need_the_tracker(self):
        captured, calls = self.launch("--input", "webcam", "--guide", str(WEBCAM_GUIDE), "--skip-webcam",
                                      missing=[("웹캠 추적기 가상 환경", "x")])
        self.assertTrue(captured["skip_tracker"])
        self.assertEqual(calls, [("webcam", False)])

    def test_missing_prerequisites_without_tracker_checks_only_avatars(self):
        with tempfile.TemporaryDirectory() as tmp:
            missing = run_demo.missing_prerequisites(tmp, Path(tmp) / "none.bvh", run_demo.INPUTS["webcam"],
                                                     with_tracker=False)
        self.assertEqual([command for _, command in missing], [run_demo.FETCH_AVATARS])


class GuideCli(FakeCli):
    """script eval에 콘솔처럼 답한다."""

    def __init__(self, answer="started", **kwargs):
        super().__init__(**kwargs)
        self.answer = answer
        self.codes = []

    def command(self, *args, timeout=60):
        result = super().command(*args, timeout=timeout)
        if args[:2] == ("script", "eval"):
            self.codes.append(args[3])
            if isinstance(self.answer, Exception):
                raise self.answer
            return {"result": self.answer}
        return result


class DemoRunGuideTests(unittest.TestCase):
    WALL = 1_800_000_000.0

    def make_demo(self, cli, **kwargs):
        clock = FakeClock()
        lines = []
        logs = Path(tempfile.mkdtemp()) / "Logs"
        demo = run_demo.Demo(cli, "/work/project", ROOT / "x.bvh", 39700, False, out=lines.append, clock=clock,
                             sleep=clock.sleep, request_path=logs / "demo-input.json",
                             input_kind=run_demo.INPUTS["webcam"], **kwargs)
        return demo, lines, clock, logs

    def test_starts_the_console_guide_and_logs_each_step(self):
        cli = GuideCli(play_mode="playing")
        demo, lines, clock, logs = self.make_demo(cli)
        guide = demo_script.load_guide(WEBCAM_GUIDE)
        wall = lambda: self.WALL + clock.now  # noqa: E731
        shown = demo.run_guide(guide, lead=3, tail=1, log_path=logs / "demo-guide.log", wall=wall)
        self.assertTrue(shown)
        self.assertEqual(demo.stop_reason, "안내 대본이 끝났다")
        # 콘솔에는 지금부터 lead초 뒤의 벽시계 시각을 넘긴다.
        self.assertEqual(len(cli.codes), 1)
        self.assertIn(f", 90.000f, {int((self.WALL + 3) * 1000)}L);", cli.codes[0])
        self.assertEqual(clock.now, 3 + 90 + 1, "the script decides the run time")
        text = (logs / "demo-guide.log").read_text(encoding="utf-8")
        self.assertIn("콘솔 안내를 켰다. 첫 단계 시작 " + run_demo.clock_stamp(self.WALL + 3), text)
        self.assertIn("  3…", text)
        # 단계마다 한 줄: 벽시계 시각(밀리초)과 대본 시작에서 잰 초
        for scene in guide.scenes:
            stamp = run_demo.clock_stamp(self.WALL + 3 + scene.at)
            self.assertRegex(text, rf"{re.escape(stamp)} \[\s*{scene.at:.2f}초\] 단계 {scene.index + 1} "
                                   rf"\({scene.at:g}~{scene.end:g}초\): {re.escape(scene.title)}")
        self.assertIn("대본 끝", text)

    def test_slow_console_does_not_shift_the_steps(self):
        # 콘솔에 묻는 데 2초가 걸려도(lead 0) 0초는 묻기 전 시각이다. 첫 단계 줄은 +2초로 찍히고 다음 단계는 제 시각이다.
        cli = GuideCli(play_mode="playing")
        demo, lines, clock, logs = self.make_demo(cli)
        original = cli.command

        def slow(*args, timeout=60):
            if args[:2] == ("script", "eval"):
                clock.sleep(2.0)
            return original(*args, timeout=timeout)

        cli.command = slow
        guide = demo_script.load_guide(WEBCAM_GUIDE)
        self.assertTrue(demo.run_guide(guide, lead=0, tail=0, log_path=logs / "g.log", wall=lambda: self.WALL + clock.now))
        self.assertIn(f", {int(self.WALL * 1000)}L);", cli.codes[0])
        text = (logs / "g.log").read_text(encoding="utf-8")
        self.assertIn("[  2.00초] 단계 1 ", text)
        self.assertIn("[ 15.00초] 단계 2 ", text)
        self.assertEqual(clock.now, 90)

    def test_console_failure_still_logs_the_steps(self):
        for answer in ("no-console", run_demo.DemoError("`unity command script eval` 실패: compile error")):
            cli = GuideCli(answer=answer, play_mode="playing")
            demo, lines, clock, logs = self.make_demo(cli)
            guide = demo_script.load_guide(WEBCAM_GUIDE)
            shown = demo.run_guide(guide, lead=0, tail=0, log_path=logs / "g.log", wall=lambda: self.WALL + clock.now)
            self.assertFalse(shown)
            text = (logs / "g.log").read_text(encoding="utf-8")
            self.assertIn("경고: 콘솔에 안내를 켜지 못했다", text)
            self.assertIn("단계 7", text)

    def test_play_stopped_during_lead_or_steps(self):
        for stop_at in (1.5, 20.0):
            cli = GuideCli(play_mode="playing")
            demo, lines, clock, logs = self.make_demo(cli)
            original = cli.editor_status

            def status():
                if clock.now >= stop_at:
                    cli.play_mode = "stopped"
                return original()

            cli.editor_status = status
            guide = demo_script.load_guide(WEBCAM_GUIDE)
            shown = demo.run_guide(guide, lead=3, tail=0, log_path=logs / "g.log", wall=lambda: self.WALL + clock.now)
            self.assertIsNone(shown, stop_at)
            self.assertEqual(demo.stop_reason, "에디터에서 Play가 꺼졌다")
            self.assertLess(clock.now, stop_at + 2)

    def test_skip_tracker_does_not_launch_it(self):
        popen = mock.Mock()
        demo, lines, clock, logs = self.make_demo(FakeCli(), skip_tracker=True, popen=popen)
        demo.start_sender(logs / "demo-sender.log")
        popen.assert_not_called()
        self.assertIsNone(demo.sender)
        self.assertFalse(demo.check_running())
        self.assertTrue(any("--skip-webcam" in line for line in lines))
        demo.cleanup()


class TerminalGuideTests(unittest.TestCase):
    """--guide의 터미널 단계 안내와 타이머(이슈 #222)."""

    WALL = 1_800_000_000.0

    def run_guide(self, tty, lead=10, threaded=False):
        clock = FakeClock()
        lines = []
        logs = Path(tempfile.mkdtemp()) / "Logs"
        demo = run_demo.Demo(GuideCli(play_mode="playing"), "/work/project", ROOT / "x.bvh", 39700, False,
                             out=lines.append, clock=clock, sleep=clock.sleep,
                             request_path=logs / "demo-input.json", input_kind=run_demo.INPUTS["webcam"])
        terminal = io.StringIO()
        terminal.isatty = lambda: tty
        guide = demo_script.load_guide(WEBCAM_GUIDE)
        shown = demo.run_guide(guide, lead=lead, tail=1, log_path=logs / "demo-guide.log",
                               wall=lambda: self.WALL + clock.now, terminal=terminal, threaded=threaded)
        self.assertTrue(shown)
        return terminal.getvalue(), (logs / "demo-guide.log").read_text(encoding="utf-8"), lines, guide

    def test_plain_output_has_lines_without_control_characters(self):
        text, log, lines, guide = self.run_guide(tty=False)
        self.assertNotIn("\r", text)
        self.assertNotIn("\x1b", text)
        self.assertEqual(lines, [], "every terminal line goes through the timer")
        rows = text.splitlines()
        # 시작 전 카운트다운: 첫 초(10)는 "10초 뒤" 줄이 대신하고, 5의 배수와 마지막 3초
        self.assertEqual([r for r in rows if r.startswith("  시작까지")],
                         [f"  시작까지 {n}초 · 첫 단계: 팔 내리고 정면에 서기" for n in (5, 3, 2, 1)])
        # 단계 1(0~15초): 15는 시작 줄이 대신, 10·5, 그리고 3·2·1
        self.assertEqual([r for r in rows if r.startswith("  단계 1 ")],
                         [f"  단계 1 · 남은 {n}초 · 다음: 두 팔 들기" for n in (10, 5, 3, 2, 1)])
        # 마지막 단계(85~90초)는 다음이 끝이다
        self.assertEqual([r for r in rows if r.startswith("  단계 7 ")],
                         [f"  단계 7 · 남은 {n}초 · 다음: 끝" for n in (3, 2, 1)])
        self.assertFalse(any("남은 0초" in r or "시작까지 0초" in r for r in rows))

    def test_step_lines_match_the_log(self):
        for tty in (False, True):
            text, log, lines, guide = self.run_guide(tty=tty)
            plain = re.sub(r"\r(\x1b\[33m)?[^\r\n]*?(\x1b\[0m)?\x1b\[K", "", text)  # 고쳐 쓴 줄을 지운다
            steps = [r for r in plain.splitlines() if "] 단계 " in r]
            self.assertEqual(steps, [r for r in log.splitlines() if "] 단계 " in r], tty)
            self.assertEqual(len(steps), len(guide.scenes))
            for scene, row in zip(guide.scenes, steps):
                self.assertTrue(row.startswith(run_demo.clock_stamp(self.WALL + 10 + scene.at) + " ["), row)
            self.assertIn("· 다음(15초): 두 팔 들기", steps[0])
            self.assertTrue(steps[-1].endswith("· 다음: 끝(90초)"))

    def test_log_keeps_the_countdown_and_no_timer(self):
        text, log, lines, guide = self.run_guide(tty=False)
        self.assertIn("  3…", log)
        self.assertNotIn("남은", log)
        self.assertNotIn("  3…", text)

    def test_tty_rewrites_one_line_in_place(self):
        text, log, lines, guide = self.run_guide(tty=True)
        self.assertIn("\r  시작까지 7초 · 첫 단계: 팔 내리고 정면에 서기\x1b[K", text)
        self.assertIn("\r  단계 2 · 남은 12초 · 다음: 한 팔 옆으로 화면 밖\x1b[K", text)
        self.assertIn("\r\x1b[33m  단계 2 · 남은 3초 · 다음: 한 팔 옆으로 화면 밖\x1b[0m\x1b[K", text)
        # 다른 줄은 고쳐 쓰던 줄을 지우고 시작하고, 끝에는 지운 채로 남긴다
        self.assertIn("\r\x1b[K" + run_demo.clock_stamp(self.WALL + 25) + " [ 15.00초] 단계 2 ", text)
        self.assertTrue(text.endswith("\n"))

    def test_without_terminal_output_is_unchanged(self):
        clock = FakeClock()
        lines = []
        logs = Path(tempfile.mkdtemp()) / "Logs"
        demo = run_demo.Demo(GuideCli(play_mode="playing"), "/work/project", ROOT / "x.bvh", 39700, False,
                             out=lines.append, clock=clock, sleep=clock.sleep,
                             request_path=logs / "demo-input.json", input_kind=run_demo.INPUTS["webcam"])
        demo.run_guide(demo_script.load_guide(WEBCAM_GUIDE), lead=3, tail=0, log_path=logs / "g.log",
                       wall=lambda: self.WALL + clock.now)
        self.assertIn("  3…", lines)
        self.assertTrue(lines[0].startswith("안내 대본: "))
        self.assertFalse(any("남은" in line for line in lines))

    def test_runner_without_note_keeps_the_scene_line(self):
        clock = FakeClock()
        lines = []
        guide = demo_script.load_guide(WEBCAM_GUIDE)
        demo_script.Runner(demo_script.guide_steps(guide), None, lines.append, clock=clock, sleep=clock.sleep,
                           label="단계").run()
        self.assertTrue(lines[1].endswith("· 사람: 카메라 정면에 상체가 들어오게 서서 팔을 편하게 내린다"), lines[1])

    def test_background_timer_flushes_each_line(self):
        # 따로 도는 타이머가 시계만 보고 센다(20배 빠른 시계, 4초 대본). 줄마다 바로 flush한다.
        script = demo_script.parse({"title": "t", "length": 4, "scenes": [
            {"at": 0, "title": "a", "screen": "s", "human": "h", "actions": [{"at": 0, "input": "webcam"}]}]})
        flushed = []

        class Stream(io.StringIO):
            def isatty(self):
                return False

            def flush(self):
                flushed.append(self.getvalue())

        t0 = time.monotonic()
        stream = Stream()
        timer = run_demo.GuideTimer(script, 0.0, stream, clock=lambda: (time.monotonic() - t0) * 20)
        timer.run_in_background(interval=0.005)
        time.sleep(0.4)
        timer.close()
        self.assertEqual(stream.getvalue().splitlines(), [f"  단계 1 · 남은 {n}초 · 다음: 끝" for n in (3, 2, 1)])
        self.assertEqual(flushed, ["".join(f"  단계 1 · 남은 {n}초 · 다음: 끝\n" for n in (3, 2, 1)[:k])
                                   for k in (1, 2, 3)])


if __name__ == "__main__":
    unittest.main()
