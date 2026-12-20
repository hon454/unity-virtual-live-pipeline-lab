import io
import os
import re
import signal
import subprocess
import tempfile
import time
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
from unittest import mock

import run_demo

# main()까지 가는 테스트가 실제 결함 제어 포트(39601~)에 bind해 보지 않게 한다. 데모가 떠 있어도 깨지지 않는다
# (이슈 #253). 포트 확인 자체는 test_run_demo_ports가 임의의 빈 포트로 본다.
_PORT_CHECK = mock.patch.object(run_demo, "wait_ports_free", lambda ports, **kwargs: [])


def setUpModule():
    _PORT_CHECK.start()


def tearDownModule():
    _PORT_CHECK.stop()



ROOT = Path(run_demo.__file__).resolve().parent.parent
PROJECT = "/work/project"


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


class FakeCli:
    """UnityCli 대역. 부른 명령을 calls에 남긴다."""

    def __init__(self, instances=(), play_mode="stopped", console=None, compiling=False):
        self.instances = list(instances)
        self.play_mode = play_mode
        self.compiling = compiling
        self.console = list(console or [])  # console_since가 차례로 돌려줄 항목 묶음
        self.calls = []
        self.fail = {}
        self.status_after_open = None

    def status(self):
        return {"instances": self.instances}

    def open(self, batchmode, timeout):
        self.calls.append(("open", batchmode))
        if self.status_after_open is not None:
            self.instances = self.status_after_open

    def close(self, timeout=30):
        self.calls.append(("close",))

    def command(self, *args, timeout=60):
        self.calls.append(args)
        key = " ".join(args[:2])
        if key in self.fail:
            raise run_demo.DemoError(self.fail[key])
        if args[:2] == ("editor.playmode", "start"):
            self.play_mode = "playing"
        if args[:2] == ("editor.playmode", "stop"):
            self.play_mode = "stopped"
        return None

    def editor_status(self):
        return {"playMode": self.play_mode, "compiling": self.compiling}

    def console_cursor(self):
        return 10, "s1"

    def console_since(self, cursor, session):
        entries = self.console.pop(0) if self.console else []
        return entries, cursor + len(entries), session

    def commands(self):
        return [c for c in self.calls if c and c[0] not in ("open", "close")]


class FakeProcess:
    def __init__(self, exit_after_polls=None):
        self.pid = 4242
        self.returncode = None
        self.signals = []
        self._polls = 0
        self._exit_after = exit_after_polls

    def poll(self):
        self._polls += 1
        if self._exit_after is not None and self._polls > self._exit_after and self.returncode is None:
            self.returncode = 1
        return self.returncode

    def send_signal(self, sig):
        self.signals.append(sig)
        self.returncode = -sig

    def wait(self, timeout=None):
        return self.returncode

    def kill(self):
        self.returncode = -9


def make_demo(cli, batchmode=False, root=PROJECT, input_kind=None, port=39600):
    clock = FakeClock()
    lines = []
    # 요청 파일은 임시 폴더에 쓴다. 이 체크아웃의 Logs/demo-input.json을 건드리지 않는다.
    request = Path(tempfile.mkdtemp()) / "Logs" / "demo-input.json"
    demo = run_demo.Demo(cli, root, ROOT / "x.bvh", port, batchmode, out=lines.append,
                         clock=clock, sleep=clock.sleep, input_kind=input_kind, request_path=request)
    demo.lines = lines
    return demo


def editor(path=PROJECT, **extra):
    return {"projectPath": path, "pid": 1, "state": "ready", **extra}


class PrerequisiteTests(unittest.TestCase):
    def make_root(self, avatars=run_demo.AVATAR_FILES, clip=True):
        tmp = Path(tempfile.mkdtemp())
        (tmp / run_demo.AVATAR_DIR).mkdir(parents=True)
        for name in avatars:
            (tmp / run_demo.AVATAR_DIR / name).write_bytes(b"x")
        clip_path = tmp / "clip.bvh"
        if clip:
            clip_path.write_text("x")
        return tmp, clip_path

    def test_nothing_missing(self):
        root, clip = self.make_root()
        self.assertEqual(run_demo.missing_prerequisites(root, clip), [])

    def test_photon_sdk_is_not_required(self):
        # make_root는 Assets/Photon을 만들지 않는다. 데모는 SDK 없이 돈다(#57).
        root, clip = self.make_root()
        self.assertFalse((root / "Assets" / "Photon").exists())
        self.assertEqual(run_demo.missing_prerequisites(root, clip), [])

    def test_missing_avatar_names_fetch_command_and_file(self):
        root, clip = self.make_root(avatars=["AvatarSample_A.vrm"])
        missing = run_demo.missing_prerequisites(root, clip)
        self.assertEqual(len(missing), 1)
        self.assertIn("AvatarSample_C.vrm", missing[0][0])
        self.assertEqual(missing[0][1], "python3 Tools/fetch_avatars.py")

    def test_main_stops_before_touching_unity_when_missing(self):
        root, clip = self.make_root(avatars=[])
        err = io.StringIO()
        with mock.patch.object(run_demo, "ROOT", root), \
                mock.patch.object(run_demo, "find_unity_cli") as find, \
                redirect_stderr(err):
            code = run_demo.main(["--clip", str(clip)])
        self.assertEqual(code, 2)
        find.assert_not_called()
        self.assertIn("python3 Tools/fetch_avatars.py", err.getvalue())
        self.assertNotIn("import_photon_fusion.sh", err.getvalue())

    def test_avatar_files_match_stage_layout(self):
        layout = (ROOT / "Assets/VirtualLive/Stage/StageLayout.cs").read_text(encoding="utf-8")
        names = re.findall(r'new StageAvatarSpec\("[^"]+", "([^"]+)"', layout)
        self.assertEqual(tuple(names), run_demo.AVATAR_FILES)

    def test_demo_scene_exists(self):
        self.assertTrue((ROOT / "Assets" / f"{run_demo.SCENE}.unity").is_file())


class EditorSelectionTests(unittest.TestCase):
    def test_picks_editor_of_this_project_only(self):
        status = {"instances": [editor("/work/main"), editor(PROJECT, pid=7)]}
        self.assertEqual(run_demo.editor_for_project(status, PROJECT)["pid"], 7)

    def test_other_checkout_is_not_ours(self):
        status = {"instances": [editor("/work/main")]}
        self.assertIsNone(run_demo.editor_for_project(status, PROJECT))

    def test_uses_open_editor_without_opening(self):
        cli = FakeCli(instances=[editor()])
        make_demo(cli).ensure_editor(60)
        self.assertNotIn(("open", False), cli.calls)

    def test_opens_editor_when_none(self):
        cli = FakeCli(instances=[editor("/work/main")])
        cli.status_after_open = [editor("/work/main"), editor()]
        demo = make_demo(cli, batchmode=True)
        demo.ensure_editor(60)
        self.assertIn(("open", True), cli.calls)
        self.assertTrue(demo.opened_editor)


class PlayTests(unittest.TestCase):
    def test_opens_stage_scene_then_starts_play(self):
        cli = FakeCli()
        make_demo(cli).enter_play()
        self.assertEqual(cli.commands(), [("scene", "open", "--path", "Scenes/Stage"),
                                          ("editor.playmode", "start")])

    def test_stops_running_play_first(self):
        cli = FakeCli(play_mode="playing")
        make_demo(cli).enter_play()
        self.assertEqual(cli.commands()[0], ("editor.playmode", "stop"))
        self.assertEqual(cli.commands()[-1], ("editor.playmode", "start"))

    def test_scene_open_failure_does_not_start_play(self):
        cli = FakeCli()
        cli.fail["scene open"] = "unsaved changes"
        demo = make_demo(cli)
        with self.assertRaises(run_demo.DemoError):
            demo.enter_play()
        self.assertFalse(demo.started_play)
        self.assertNotIn(("editor.playmode", "start"), cli.commands())

    def test_waits_for_stage_ready_log(self):
        cli = FakeCli(console=[[], [{"message": "other"}],
                               [{"message": "[Stage] ready: 2 avatars, 6 lights, 3 shots, live Wide"}]])
        demo = make_demo(cli)
        line = demo.wait_stage_ready(10, "s1")
        self.assertTrue(line.startswith("[Stage] ready: 2 avatars"))

    def test_missing_avatar_log_is_an_error(self):
        cli = FakeCli(console=[[{"message": "[Stage] avatar files missing in X: AvatarSample_C.vrm."}]])
        with self.assertRaises(run_demo.DemoError):
            make_demo(cli).wait_stage_ready(10, "s1")

    def test_ready_timeout(self):
        cli = FakeCli()
        with self.assertRaises(run_demo.DemoError):
            make_demo(cli).wait_stage_ready(10, "s1", timeout=5)


class LifecycleTests(unittest.TestCase):
    def test_watch_ends_after_duration(self):
        cli = FakeCli(play_mode="playing")
        demo = make_demo(cli)
        demo.sender = FakeProcess()
        demo.watch(duration=5)
        self.assertIn("5초", demo.stop_reason)

    def test_watch_ends_when_play_stopped_in_editor(self):
        cli = FakeCli(play_mode="stopped")
        demo = make_demo(cli)
        demo.sender = FakeProcess()
        demo.started_play = True
        demo.watch()
        self.assertIn("Play", demo.stop_reason)
        self.assertFalse(demo.started_play)

    def test_watch_ends_when_sender_exits(self):
        cli = FakeCli(play_mode="playing")
        demo = make_demo(cli)
        demo.sender = FakeProcess(exit_after_polls=2)
        demo.watch()
        self.assertIn("송신기", demo.stop_reason)

    def test_cleanup_stops_sender_and_play(self):
        cli = FakeCli(play_mode="playing")
        demo = make_demo(cli)
        demo.sender = FakeProcess()
        demo.started_play = True
        demo.cleanup()
        self.assertIsNotNone(demo.sender.returncode)
        self.assertEqual(len(demo.sender.signals), 1)
        self.assertIn(("editor.playmode", "stop"), cli.commands())
        self.assertNotIn(("close",), cli.calls)

    def test_cleanup_closes_only_batchmode_editor_it_opened(self):
        for batchmode, opened, closes in [(True, True, True), (False, True, False), (True, False, False)]:
            cli = FakeCli()
            demo = make_demo(cli, batchmode=batchmode)
            demo.opened_editor = opened
            demo.cleanup()
            self.assertEqual(("close",) in cli.calls, closes, (batchmode, opened))

    def test_start_sender_runs_short_clip_in_background(self):
        demo = make_demo(FakeCli())
        popen = mock.Mock(return_value=FakeProcess())
        demo.popen = popen
        with tempfile.TemporaryDirectory() as tmp:
            demo.start_sender(Path(tmp) / "sender.log")
            demo.cleanup()
        cmd = popen.call_args.args[0]
        self.assertIn(str(run_demo.SENDER), cmd)
        self.assertEqual(cmd[cmd.index("--port") + 1], "39600")
        self.assertTrue(popen.call_args.kwargs["start_new_session"])

    def test_start_sender_passes_fault_options(self):
        demo = make_demo(FakeCli())
        demo.fault_args = run_demo.fault_args(run_demo.argparse.Namespace(
            seed=7, fault_dropout="0.05:0.5", fault_occlusion=["left-arm:0.1:1.0", "head:0.1:1"],
            fault_jitter=["all:2", "left-arm:5:0.2:1"]))
        popen = mock.Mock(return_value=FakeProcess())
        demo.popen = popen
        with tempfile.TemporaryDirectory() as tmp:
            demo.start_sender(Path(tmp) / "sender.log")
            demo.cleanup()
        cmd = popen.call_args.args[0]
        tail = cmd[cmd.index("--port") + 2:]
        self.assertEqual(tail, ["--seed", "7", "--fault-dropout", "0.05:0.5",
                                "--fault-occlusion", "left-arm:0.1:1.0", "--fault-occlusion", "head:0.1:1",
                                "--fault-jitter", "all:2", "--fault-jitter", "left-arm:5:0.2:1",
                                "--fault-log", str(run_demo.FAULT_LOG)])

    def test_no_fault_options_by_default(self):
        demo = make_demo(FakeCli())
        popen = mock.Mock(return_value=FakeProcess())
        demo.popen = popen
        with tempfile.TemporaryDirectory() as tmp:
            demo.start_sender(Path(tmp) / "sender.log")
            demo.cleanup()
        cmd = popen.call_args.args[0]
        self.assertFalse(any(a.startswith("--fault") or a == "--seed" for a in cmd))

    def test_control_port_reaches_sender_with_fault_log(self):
        demo = make_demo(FakeCli())
        demo.control_port = 39671
        popen = mock.Mock(return_value=FakeProcess())
        demo.popen = popen
        with tempfile.TemporaryDirectory() as tmp:
            demo.start_sender(Path(tmp) / "sender.log")
            demo.cleanup()
        cmd = popen.call_args.args[0]
        self.assertEqual(cmd[cmd.index("--control-port") + 1], "39671")
        self.assertEqual(cmd[cmd.index("--fault-log") + 1], str(run_demo.FAULT_LOG))

    def test_control_port_defaults_match_sender_and_console(self):
        import sender_control
        self.assertEqual(run_demo.DEFAULT_CONTROL_PORT, sender_control.DEFAULT_PORT)
        console = (run_demo.ROOT / "Assets" / "VirtualLive" / "Console" / "SenderFaultControl.cs").read_text(encoding="utf-8")
        self.assertIn(f"DefaultPort = {sender_control.DEFAULT_PORT};", console)

    def test_default_clip_is_short_dance(self):
        self.assertIn("dance-short", run_demo.DEFAULT_CLIP.name)


class InputTests(unittest.TestCase):
    def start(self, demo):
        popen = mock.Mock(return_value=FakeProcess())
        demo.popen = popen
        with tempfile.TemporaryDirectory() as tmp:
            demo.start_sender(Path(tmp) / "sender.log")
            demo.cleanup()
        return popen.call_args.args[0]

    def test_bvh_is_the_default_input(self):
        demo = make_demo(FakeCli())
        self.assertEqual(demo.input.name, "bvh")
        cmd = self.start(demo)
        self.assertIn(str(run_demo.SENDER), cmd)

    def test_mvn_input_runs_mvn_sender_with_control_port(self):
        demo = make_demo(FakeCli(), input_kind=run_demo.INPUTS["mvn"], port=9763)
        demo.control_port = 39671
        cmd = self.start(demo)
        self.assertIn(str(run_demo.ROOT / "Tools" / "mvn_udp_sender.py"), cmd)
        self.assertNotIn(str(run_demo.SENDER), cmd)
        self.assertEqual(cmd[cmd.index("--port") + 1], "9763")
        self.assertEqual(cmd[cmd.index("--control-port") + 1], "39671")

    def test_vmc_input_runs_vmc_sender_with_control_port(self):
        demo = make_demo(FakeCli(), input_kind=run_demo.INPUTS["vmc"], port=39539)
        demo.control_port = 39671
        cmd = self.start(demo)
        self.assertIn(str(run_demo.ROOT / "Tools" / "vmc_udp_sender.py"), cmd)
        self.assertNotIn(str(run_demo.SENDER), cmd)
        self.assertEqual(cmd[cmd.index("--port") + 1], "39539")
        self.assertEqual(cmd[cmd.index("--control-port") + 1], "39671")
        demo.write_input_request()
        self.assertEqual(run_demo.json.loads(demo.request_path.read_text(encoding="utf-8")),
                         {"input": "vmc", "port": 39539, "controlPort": 39671})

    def test_request_file_names_input_and_port_and_is_removed(self):
        demo = make_demo(FakeCli(), input_kind=run_demo.INPUTS["mvn"], port=9763)
        demo.write_input_request()
        self.assertEqual(run_demo.json.loads(demo.request_path.read_text(encoding="utf-8")),
                         {"input": "mvn", "port": 9763})
        demo.control_port = 39671
        demo.write_input_request()
        self.assertEqual(run_demo.json.loads(demo.request_path.read_text(encoding="utf-8")),
                         {"input": "mvn", "port": 9763, "controlPort": 39671})
        demo.cleanup()
        self.assertFalse(demo.request_path.exists())

    def test_cleanup_without_request_file_is_fine(self):
        demo = make_demo(FakeCli())
        demo.cleanup()
        self.assertFalse(demo.request_path.exists())

    def test_request_file_is_the_one_the_selector_reads(self):
        selector = (run_demo.ROOT / "Assets" / "VirtualLive" / "Console" / "MotionInputSelector.cs").read_text(encoding="utf-8")
        self.assertEqual(run_demo.INPUT_REQUEST.parent, run_demo.ROOT / "Logs")
        self.assertIn(f'RequestFileName = "{run_demo.INPUT_REQUEST.name}";', selector)

    def test_inputs_match_selector_and_adapters(self):
        selector = (run_demo.ROOT / "Assets" / "VirtualLive" / "Console" / "MotionInputSelector.cs").read_text(encoding="utf-8")
        names = re.findall(r'new MotionInput\("(\w+)"', selector)
        self.assertEqual(sorted(names), sorted(run_demo.INPUTS))
        adapters = {
            "bvh": ROOT / "Assets" / "VirtualLive" / "Input" / "Bvh" / "BvhUdpMotionSource.cs",
            "mvn": ROOT / "Assets" / "VirtualLive" / "Input" / "Mvn" / "MvnUdpMotionSource.cs",
            "vmc": ROOT / "Assets" / "VirtualLive" / "Input" / "Vmc" / "VmcUdpMotionSource.cs",
            "webcam": ROOT / "Assets" / "VirtualLive" / "Input" / "Webcam" / "WebcamUdpMotionSource.cs",
        }
        vmc_names = ROOT / "Assets" / "VirtualLive" / "Input" / "Vmc" / "VmcNames.cs"
        for name, kind in run_demo.INPUTS.items():
            self.assertTrue(kind.sender.is_file(), kind.sender)
            text = adapters[name].read_text(encoding="utf-8")
            if name == "vmc":  # VMC 어댑터와 VMC 출력은 VmcNames의 한 값을 쓴다(#281)
                self.assertIn("public const int DefaultPort = VmcNames.DefaultPort;", text, name)
                text = vmc_names.read_text(encoding="utf-8")
            self.assertRegex(text, rf"public const int DefaultPort = {kind.port};", name)

    def test_main_passes_input_and_its_default_port(self):
        seen = {}

        class StopDemo(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                seen["input"] = self.input.name
                seen["port"] = self.port
                raise run_demo.DemoError("stop")

        for argv, expected in [([], ("bvh", 39600)), (["--input", "mvn"], ("mvn", 9763)),
                               (["--input", "mvn", "--port", "9800"], ("mvn", 9800)),
                               (["--input", "vmc"], ("vmc", 39539)),
                               (["--input", "webcam"], ("webcam", 39700))]:
            with mock.patch.object(run_demo, "Demo", StopDemo), \
                    mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                    mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                    mock.patch.object(run_demo.signal, "signal"), \
                    redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
                self.assertEqual(run_demo.main(argv), 1)
            self.assertEqual((seen["input"], seen["port"]), expected, argv)


class MultipleInputsTests(unittest.TestCase):
    """--inputs: 송신기 여러 개를 함께 띄우고 요청 파일에 모두 적는다. 콘솔이 Play 중에 그 사이를 바꾼다(#182)."""

    def demo_with(self, names, base=39601):
        kinds = run_demo.parse_inputs(names)
        controls = run_demo.assign_control_ports(kinds, base)
        demo = make_demo(FakeCli(), input_kind=kinds[0], port=kinds[0].port)
        demo.control_port = controls[0]
        demo.extra = [run_demo.Feed(k, k.port, c) for k, c in zip(kinds[1:], controls[1:])]
        return demo

    def start(self, demo):
        processes = []

        def popen(cmd, **kwargs):
            process = FakeProcess()
            process.cmd = cmd
            processes.append(process)
            return process

        demo.popen = popen
        log = Path(tempfile.mkdtemp()) / "demo-sender.log"
        demo.start_sender(log)
        return processes, log

    @staticmethod
    def arg(cmd, flag):
        return cmd[cmd.index(flag) + 1] if flag in cmd else None

    def test_parse_inputs(self):
        self.assertEqual([k.name for k in run_demo.parse_inputs("bvh, VMC")], ["bvh", "vmc"])
        for bad in ("", "bvh,kinect", "bvh,bvh"):
            with self.assertRaises(run_demo.DemoError, msg=bad):
                run_demo.parse_inputs(bad)

    def test_control_ports_do_not_overlap_and_skip_trackers(self):
        kinds = run_demo.parse_inputs("bvh,mvn,webcam,vmc")
        self.assertEqual(run_demo.assign_control_ports(kinds, 39601), [39601, 39602, 0, 39603])
        self.assertEqual(run_demo.assign_control_ports(kinds, 0), [0, 0, 0, 0])
        # 입력 포트와 겹치는 번호는 건너뛴다
        self.assertEqual(run_demo.assign_control_ports(run_demo.parse_inputs("mvn,bvh"), 39599), [39599, 39601])

    def test_starts_one_sender_per_input_on_distinct_ports(self):
        demo = self.demo_with("bvh,mvn,vmc")
        processes, log = self.start(demo)
        self.assertEqual(len(processes), 3)
        senders = [p.cmd[2] for p in processes]
        self.assertEqual(senders, [str(run_demo.INPUTS[n].sender) for n in ("bvh", "mvn", "vmc")])
        ports = [self.arg(p.cmd, "--port") for p in processes]
        self.assertEqual(ports, ["39600", "9763", "39539"])
        controls = [self.arg(p.cmd, "--control-port") for p in processes]
        self.assertEqual(controls, ["39601", "39602", "39603"])
        self.assertEqual(len(set(ports + controls)), 6, "no port is used twice")
        fault_logs = [self.arg(p.cmd, "--fault-log") for p in processes]
        self.assertEqual(len(set(fault_logs)), 3, "each sender writes its own fault log")
        self.assertEqual(fault_logs[0], str(run_demo.FAULT_LOG))
        self.assertEqual([f.log_path.name for f in demo.extra], ["demo-sender-mvn.log", "demo-sender-vmc.log"])
        demo.cleanup()
        for process in processes:
            self.assertEqual(process.signals, [signal.SIGINT])

    def test_request_file_lists_every_launched_input(self):
        demo = self.demo_with("bvh,vmc,webcam")
        demo.write_input_request()
        request = run_demo.json.loads(demo.request_path.read_text(encoding="utf-8"))
        self.assertEqual(request["input"], "bvh")
        self.assertEqual(request["port"], 39600)
        self.assertEqual(request["controlPort"], 39601)
        self.assertEqual(request["inputs"], [
            {"input": "bvh", "port": 39600, "controlPort": 39601},
            {"input": "vmc", "port": 39539, "controlPort": 39602},
            {"input": "webcam", "port": 39700, "controlPort": 0},
        ])
        demo.cleanup()
        self.assertFalse(demo.request_path.exists())

    def test_single_input_request_has_no_inputs_list(self):
        demo = self.demo_with("mvn")
        demo.write_input_request()
        self.assertNotIn("inputs", run_demo.json.loads(demo.request_path.read_text(encoding="utf-8")))

    def test_tracker_among_senders_gets_no_faults(self):
        demo = self.demo_with("bvh,webcam")
        demo.fault_args = ["--fault-dropout", "0.1:1"]
        processes, _ = self.start(demo)
        self.assertIn("--fault-dropout", processes[0].cmd)
        self.assertNotIn("--fault-dropout", processes[1].cmd)
        self.assertNotIn("--control-port", processes[1].cmd)
        demo.cleanup()

    def test_any_launched_input_exiting_ends_the_demo(self):
        demo = self.demo_with("bvh,vmc")
        demo.sender = FakeProcess()
        demo.extra[0].process = FakeProcess(exit_after_polls=1)
        self.assertFalse(demo.check_running())
        self.assertTrue(demo.check_running())
        self.assertIn("vmc", demo.stop_reason)

    def run_main(self, argv):
        seen = {}

        class StopDemo(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                seen.update(input=self.input.name, port=self.port, control=self.control_port,
                            extra=[(f.kind.name, f.port, f.control_port) for f in self.extra])
                raise run_demo.DemoError("stop")

        err = io.StringIO()
        with mock.patch.object(run_demo, "Demo", StopDemo), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(io.StringIO()), redirect_stderr(err):
            code = run_demo.main(argv)
        return code, seen, err.getvalue()

    def test_main_inputs_starts_with_the_first_and_launches_the_rest(self):
        code, seen, _ = self.run_main(["--inputs", "vmc,bvh"])
        self.assertEqual(code, 1)  # StopDemo가 멈춘다
        self.assertEqual((seen["input"], seen["port"], seen["control"]), ("vmc", 39539, 39601))
        self.assertEqual(seen["extra"], [("bvh", 39600, 39602)])

    def test_main_rejects_bad_inputs_and_port_with_several(self):
        for argv in (["--inputs", "bvh,kinect"], ["--inputs", "bvh,vmc", "--port", "9000"],
                     ["--inputs", "webcam", "--control-port", "39601"]):
            code, seen, err = self.run_main(argv)
            self.assertEqual(code, 2, argv)
            self.assertEqual(seen, {}, argv)
            self.assertTrue(err.strip(), argv)
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            run_demo.main(["--input", "bvh", "--inputs", "bvh,vmc"])

    def test_main_allows_faults_when_a_sender_is_among_trackers(self):
        code, seen, _ = self.run_main(["--inputs", "webcam,bvh", "--fault-dropout", "0.1:1"])
        self.assertEqual(code, 1)
        self.assertEqual(seen["control"], 0)
        self.assertEqual(seen["extra"], [("bvh", 39600, 39601)])


class WebcamTests(unittest.TestCase):
    """--input webcam: 송신기 대신 추적기를 가상 환경의 python으로 띄우고, 결함 제어가 없다고 무대에 알린다."""

    def kind(self):
        return run_demo.INPUTS["webcam"]

    def start(self, demo, process=None):
        demo.popen = mock.Mock(return_value=process or FakeProcess())
        log = Path(tempfile.mkdtemp()) / "tracker.log"
        demo.start_sender(log)
        return demo.popen.call_args.args[0], log

    def test_webcam_runs_tracker_with_venv_python_port_and_camera(self):
        demo = make_demo(FakeCli(), input_kind=self.kind(), port=39700)
        demo.camera = 1
        cmd, _ = self.start(demo)
        demo.cleanup()
        self.assertEqual(cmd[0], str(run_demo.venv_python(run_demo.WEBCAM_VENV)))
        self.assertIn(str(run_demo.ROOT / "Tools" / "webcam" / ".venv"), cmd[0])
        self.assertIn(str(run_demo.TRACKER), cmd)
        self.assertTrue(run_demo.TRACKER.is_file())
        self.assertEqual(cmd[cmd.index("--port") + 1], "39700")
        self.assertEqual(cmd[cmd.index("--camera") + 1], "1")
        for absent in ("--clip", "--control-port", "--fault-log", "--seed"):
            self.assertNotIn(absent, cmd)
        self.assertTrue(any("추적기 시작(webcam)" in line for line in demo.lines), demo.lines)

    def test_webcam_video_replaces_the_camera_and_loops(self):
        demo = make_demo(FakeCli(), input_kind=self.kind(), port=39700)
        demo.webcam_video = "/clips/take.mp4"
        cmd, _ = self.start(demo)
        demo.cleanup()
        self.assertEqual(cmd[cmd.index("--video") + 1], "/clips/take.mp4")
        self.assertIn("--loop", cmd)
        self.assertNotIn("--camera", cmd)
        self.assertTrue(any("영상 take.mp4(되풀이)" in line for line in demo.lines), demo.lines)

    def test_webcam_video_must_exist(self):
        err = io.StringIO()
        with redirect_stderr(err), redirect_stdout(io.StringIO()):
            code = run_demo.main(["--input", "webcam", "--webcam-video", "/nonexistent/take.mp4"])
        self.assertEqual(code, 2)
        self.assertIn("--webcam-video", err.getvalue())

    def test_tracker_never_gets_fault_options_or_control_port(self):
        demo = make_demo(FakeCli(), input_kind=self.kind(), port=39700)
        demo.control_port = 39671
        demo.fault_args = ["--fault-dropout", "0.1:1"]
        cmd, _ = self.start(demo)
        demo.cleanup()
        self.assertNotIn("--control-port", cmd)
        self.assertNotIn("--fault-dropout", cmd)

    def test_request_file_says_no_fault_control(self):
        demo = make_demo(FakeCli(), input_kind=self.kind(), port=39700)
        demo.control_port = 39671  # 추적기에는 쓰지 않는다
        demo.write_input_request()
        self.assertEqual(run_demo.json.loads(demo.request_path.read_text(encoding="utf-8")),
                         {"input": "webcam", "port": 39700, "controlPort": 0})
        demo.cleanup()
        self.assertFalse(demo.request_path.exists())

    def test_tracker_port_matches_stream_and_adapter(self):
        import webcam_stream
        self.assertEqual(self.kind().port, webcam_stream.DEFAULT_PORT)
        adapter = (ROOT / "Assets" / "VirtualLive" / "Input" / "Webcam" / "WebcamUdpMotionSource.cs").read_text(encoding="utf-8")
        self.assertIn(f"DefaultPort = {webcam_stream.DEFAULT_PORT};", adapter)

    def test_webcam_models_match_fetch_script(self):
        import fetch_webcam_models
        self.assertEqual(run_demo.WEBCAM_MODELS, (fetch_webcam_models.FACE.name, fetch_webcam_models.POSE.name))
        self.assertEqual(run_demo.WEBCAM_DIR / "models", fetch_webcam_models.DEST)

    def test_venv_python_path(self):
        venv = Path("/v")
        self.assertEqual(run_demo.venv_python(venv, windows=False), venv / "bin" / "python")
        self.assertEqual(run_demo.venv_python(venv, windows=True), venv / "Scripts" / "python.exe")

    # 준비물: 클립 대신 가상 환경과 모델
    def make_root(self, venv=True, models=run_demo.WEBCAM_MODELS):
        tmp = Path(tempfile.mkdtemp())
        (tmp / run_demo.AVATAR_DIR).mkdir(parents=True)
        for name in run_demo.AVATAR_FILES:
            (tmp / run_demo.AVATAR_DIR / name).write_bytes(b"x")
        if venv:
            python = run_demo.venv_python(tmp / "Tools" / "webcam" / ".venv")
            python.parent.mkdir(parents=True)
            python.write_text("")
        (tmp / "Tools" / "webcam" / "models").mkdir(parents=True, exist_ok=True)
        for name in models:
            (tmp / "Tools" / "webcam" / "models" / name).write_bytes(b"x")
        return tmp

    def test_ready_webcam_needs_no_clip(self):
        root = self.make_root()
        self.assertEqual(run_demo.missing_prerequisites(root, root / "no-clip.bvh", self.kind()), [])

    def test_missing_venv_names_how_to_make_it(self):
        root = self.make_root(venv=False)
        missing = run_demo.missing_prerequisites(root, root / "no-clip.bvh", self.kind())
        self.assertEqual(len(missing), 1)
        what, command = missing[0]
        self.assertIn("가상 환경", what)
        self.assertIn("python3 -m venv Tools/webcam/.venv", command)
        self.assertIn("pip install -r Tools/webcam/requirements.txt", command)

    def test_missing_models_names_fetch_command(self):
        root = self.make_root(models=("face_landmarker.task",))
        missing = run_demo.missing_prerequisites(root, root / "no-clip.bvh", self.kind())
        self.assertEqual(missing, [("웹캠 모델 (pose_landmarker_full.task)", "python3 Tools/fetch_webcam_models.py")])

    def test_main_without_venv_prints_guidance_and_touches_nothing(self):
        stderr = io.StringIO()
        with mock.patch.object(run_demo, "ROOT", self.make_root(venv=False)), \
                mock.patch.object(run_demo, "find_unity_cli") as find_cli, \
                redirect_stderr(stderr), redirect_stdout(io.StringIO()):
            self.assertEqual(run_demo.main(["--input", "webcam"]), 2)
        find_cli.assert_not_called()
        self.assertIn("python3 -m venv Tools/webcam/.venv", stderr.getvalue())

    def test_main_rejects_fault_options_for_webcam(self):
        for extra in (["--fault-dropout", "0.1:1"], ["--seed", "3"], ["--control-port", "39601"]):
            stderr = io.StringIO()
            with mock.patch.object(run_demo, "missing_prerequisites") as missing, \
                    redirect_stderr(stderr), redirect_stdout(io.StringIO()):
                self.assertEqual(run_demo.main(["--input", "webcam", *extra]), 2, extra)
            missing.assert_not_called()
            self.assertIn("결함", stderr.getvalue())

    def test_main_gives_tracker_no_control_port_and_the_camera(self):
        seen = {}

        class StopDemo(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                seen.update(control=self.control_port, camera=self.camera, faults=self.fault_args)
                raise run_demo.DemoError("stop")

        with mock.patch.object(run_demo, "Demo", StopDemo), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
            self.assertEqual(run_demo.main(["--input", "webcam", "--camera", "2", "--control-port", "0"]), 1)
        self.assertEqual(seen, {"control": 0, "camera": 2, "faults": []})

    # 추적기가 멈춤: 이유를 한 줄로
    def test_tracker_exit_reason_is_its_last_line(self):
        demo = make_demo(FakeCli(), input_kind=self.kind(), port=39700)
        process = FakeProcess()
        _, log = self.start(demo, process)
        log.write_text("webcam_tracker: 카메라 0번을 열 수 없다(없거나 카메라 권한이 없다)\n", encoding="utf-8")
        process.returncode = 2
        self.assertTrue(demo.check_running())
        self.assertEqual(demo.stop_reason,
                         "추적기가 끝났다(종료 코드 2): webcam_tracker: 카메라 0번을 열 수 없다(없거나 카메라 권한이 없다)")
        self.assertTrue(demo.sender_failed)
        demo.cleanup()

    def test_tracker_exit_while_waiting_for_stage_stops_at_once(self):
        cli = FakeCli()
        demo = make_demo(cli, input_kind=self.kind(), port=39700)
        process = FakeProcess()
        _, log = self.start(demo, process)
        log.write_text("webcam_tracker: MediaPipe나 OpenCV를 불러올 수 없다(No module named 'cv2').\n",
                       encoding="utf-8")
        process.returncode = 2
        with self.assertRaises(run_demo.SenderStopped):
            demo.wait_stage_ready(10, "s1")
        self.assertIn("No module named 'cv2'", demo.stop_reason)
        demo.cleanup()

    def test_main_prints_one_line_and_fails_when_tracker_stops(self):
        reason = "webcam_tracker: 카메라 0번을 열 수 없다(없거나 카메라 권한이 없다)"

        class CameraMissingDemo(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                pass

            def start_sender(self, log_path):
                self.input = run_demo.INPUTS["webcam"]
                self.sender = FakeProcess()
                self.sender.returncode = 2
                self.sender_log_path = Path(tempfile.mkdtemp()) / "tracker.log"
                self.sender_log_path.write_text(reason + "\n", encoding="utf-8")

            def write_input_request(self):
                pass

            def enter_play(self):
                self.started_play = True
                return 0, "s"

        cli = FakeCli()
        stdout, stderr = io.StringIO(), io.StringIO()
        with mock.patch.object(run_demo, "Demo", CameraMissingDemo), \
                mock.patch.object(run_demo, "UnityCli", return_value=cli), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(stdout), redirect_stderr(stderr):
            self.assertEqual(run_demo.main(["--input", "webcam"]), 1)
        out = stdout.getvalue().splitlines()
        self.assertIn(f"끝낸다: 추적기가 끝났다(종료 코드 2): {reason}", out)
        self.assertEqual(sum(reason in line for line in out + stderr.getvalue().splitlines()), 1)
        self.assertIn(("editor.playmode", "stop"), cli.calls)

    def test_real_fake_tracker_exit_is_reported(self):
        # 진짜 자식 프로세스: 추적기처럼 stderr에 이유 한 줄을 찍고 2로 끝나는 가짜 추적기
        tmp = Path(tempfile.mkdtemp())
        fake = tmp / "fake_tracker.py"
        fake.write_text("import sys\nprint('webcam_tracker: 카메라 0번을 열 수 없다(없거나 카메라 권한이 없다)', "
                        "file=sys.stderr)\nsys.exit(2)\n", encoding="utf-8")
        kind = run_demo.InputKind("webcam", fake, 39700, tracker=True, python=run_demo.sys.executable)
        demo = make_demo(FakeCli(), input_kind=kind, port=0)
        demo.root = tmp
        demo.start_sender(tmp / "tracker.log")
        demo.sender.wait(timeout=10)
        self.assertTrue(demo.check_running())
        self.assertEqual(demo.stop_reason,
                         "추적기가 끝났다(종료 코드 2): webcam_tracker: 카메라 0번을 열 수 없다(없거나 카메라 권한이 없다)")
        demo.cleanup()

    def test_sender_exit_with_zero_adds_no_log_line(self):
        demo = make_demo(FakeCli(), input_kind=run_demo.INPUTS["mvn"], port=9763)
        process = FakeProcess()
        _, log = self.start(demo, process)
        log.write_text("sent 100 frames\n", encoding="utf-8")
        process.returncode = 0
        self.assertTrue(demo.check_running())
        self.assertEqual(demo.stop_reason, "송신기가 끝났다(종료 코드 0)")
        self.assertFalse(demo.sender_failed)
        demo.cleanup()


class StopSignalTests(unittest.TestCase):
    def test_sigterm_and_sighup_stop_like_ctrl_c(self):
        handlers = {}
        run_demo.install_stop_signals(lambda sig, handler: handlers.__setitem__(sig, handler))
        self.assertEqual(set(handlers), {signal.SIGTERM, signal.SIGHUP})
        for handler in handlers.values():
            with self.assertRaises(KeyboardInterrupt):
                handler(signal.SIGHUP, None)

    def test_interrupt_after_request_removes_it_and_stops_sender(self):
        demo = make_demo(FakeCli(), input_kind=run_demo.INPUTS["mvn"], port=9763)
        demo.sender = FakeProcess()
        demo.write_input_request()
        try:
            run_demo._stop(signal.SIGHUP, None)
        except KeyboardInterrupt:
            demo.cleanup()
        self.assertFalse(demo.request_path.exists())
        self.assertIsNotNone(demo.sender.returncode)


class ClosedTerminalTests(unittest.TestCase):
    """터미널을 닫으면(SIGHUP) 그 뒤의 print가 OSError(EIO)를 낸다. 정리는 멈추지 않아야 한다."""

    @staticmethod
    def broken_out(*_args, **_kwargs):
        raise OSError(5, "Input/output error")

    def test_cleanup_removes_request_and_stops_sender_when_output_fails(self):
        cli = FakeCli(play_mode="playing")
        demo = make_demo(cli, input_kind=run_demo.INPUTS["mvn"], port=9763)
        demo.out = run_demo.quiet(self.broken_out)
        demo.sender = FakeProcess()
        demo.started_play = True
        demo.write_input_request()
        demo.cleanup()
        self.assertFalse(demo.request_path.exists())
        self.assertIsNotNone(demo.sender.returncode)
        self.assertIn(("editor.playmode", "stop"), cli.commands())

    def test_demo_wraps_its_output(self):
        demo = run_demo.Demo(FakeCli(), PROJECT, ROOT / "x.bvh", 39600, False, out=self.broken_out,
                             request_path=Path(tempfile.mkdtemp()) / "demo-input.json")
        demo.out("이 줄은 버려진다")  # 예외 없음

    def test_say_ignores_closed_terminal(self):
        with mock.patch("builtins.print", side_effect=OSError(5, "Input/output error")):
            run_demo.say("끝낸다: SIGHUP")

    def test_sighup_in_main_still_removes_request(self):
        request = Path(tempfile.mkdtemp()) / "Logs" / "demo-input.json"
        seen = {}

        class HangUpDemo(run_demo.Demo):
            def __init__(self, *args, **kwargs):
                kwargs["request_path"] = request
                super().__init__(*args, **kwargs)
                self.popen = mock.Mock(return_value=FakeProcess())
                seen["demo"] = self

            def ensure_editor(self, open_timeout):
                pass

            def enter_play(self):
                seen["written"] = request.exists()
                run_demo._stop(signal.SIGHUP, None)

        with mock.patch.object(run_demo, "Demo", HangUpDemo), \
                mock.patch.object(run_demo, "UnityCli", return_value=FakeCli()), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo, "install_stop_signals"), \
                mock.patch.object(run_demo, "ROOT", Path(tempfile.mkdtemp())), \
                mock.patch("builtins.print", side_effect=OSError(5, "Input/output error")):
            self.assertEqual(run_demo.main(["--input", "mvn"]), 0)
        demo = seen["demo"]
        self.assertTrue(seen["written"])
        self.assertEqual(demo.stop_reason, "SIGHUP")
        self.assertFalse(request.exists())
        self.assertIsNotNone(demo.sender.returncode)


class UnityCliTests(unittest.TestCase):
    def run_result(self, code, out):
        return mock.Mock(return_value=mock.Mock(returncode=code, stdout=out, stderr=""))

    def test_command_targets_this_project(self):
        run = self.run_result(0, '{"playMode": "playing"}')
        cli = run_demo.UnityCli("unity", PROJECT, run=run)
        self.assertEqual(cli.editor_status()["playMode"], "playing")
        args = run.call_args.args[0]
        self.assertEqual(args[args.index("--project-path") + 1], PROJECT)

    def test_command_failure_raises_with_message(self):
        run = self.run_result(6, '{"success": false, "errors": [{"message": "in play mode"}]}')
        cli = run_demo.UnityCli("unity", PROJECT, run=run)
        with self.assertRaisesRegex(run_demo.DemoError, "in play mode"):
            cli.command("scene", "open", "--path", "Scenes/Stage")

    def test_status_with_no_editor_is_empty(self):
        out = '{"success": false, "data": {"instances": []}, "errors": [{"code": "STATUS_NO_INSTANCES"}]}'
        cli = run_demo.UnityCli("unity", PROJECT, run=self.run_result(1, out))
        self.assertEqual(cli.status(), {"instances": []})

    def test_status_other_failure_raises(self):
        out = '{"success": false, "errors": [{"code": "OTHER", "message": "boom"}]}'
        cli = run_demo.UnityCli("unity", PROJECT, run=self.run_result(1, out))
        with self.assertRaises(run_demo.DemoError):
            cli.status()

    def test_open_terms_dialog_gives_hint(self):
        proc = mock.Mock(returncode=1)
        proc.communicate.return_value = (
            "Error: The Unity Editor stopped at the “Unity Editor Software Terms” dialog.", "")
        cli = run_demo.UnityCli("unity", PROJECT, popen=mock.Mock(return_value=proc))
        with self.assertRaisesRegex(run_demo.DemoError, "--batchmode"):
            cli.open(False, 60)

    def test_open_runs_in_its_own_session(self):
        proc = mock.Mock(returncode=0)
        proc.communicate.return_value = ("", "")
        popen = mock.Mock(return_value=proc)
        run_demo.UnityCli("unity", PROJECT, popen=popen).open(True, 60)
        self.assertTrue(popen.call_args.kwargs["start_new_session"])
        self.assertIn("--batchmode", popen.call_args.args[0])


class InterruptedOpenTests(unittest.TestCase):
    """에디터가 열리는 중에 Ctrl+C. 가짜 `unity`(셸 스크립트)가 "에디터"로 자식 프로세스를 띄우고 기다린다."""

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.pid_file = Path(self.tmp.name) / "editor.pid"
        self.exe = Path(self.tmp.name) / "unity"
        self.exe.write_text(f"#!/bin/sh\nsleep 300 &\necho $! > '{self.pid_file}'\nwait\n")
        self.exe.chmod(0o755)

    def open_and_interrupt(self, batchmode):
        pid_file = self.pid_file

        class InterruptedPopen(subprocess.Popen):
            def communicate(self, *args, **kwargs):
                deadline = time.monotonic() + 5
                while not pid_file.exists() and time.monotonic() < deadline:
                    time.sleep(0.05)
                raise KeyboardInterrupt

        cli = run_demo.UnityCli(str(self.exe), PROJECT, popen=InterruptedPopen)
        with redirect_stdout(io.StringIO()), self.assertRaises(KeyboardInterrupt):
            cli.open(batchmode, 60)
        return int(pid_file.read_text())

    def test_batchmode_editor_is_stopped(self):
        editor = self.open_and_interrupt(batchmode=True)
        self.assertFalse(alive(editor), "batchmode editor left running")

    def test_windowed_editor_is_left_open(self):
        editor = self.open_and_interrupt(batchmode=False)
        self.addCleanup(os.kill, editor, signal.SIGKILL)
        self.assertTrue(alive(editor))


def alive(pid):
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    return True


if __name__ == "__main__":
    unittest.main()


class ExternalToolTests(unittest.TestCase):
    """--external과 --vmc-out: 송신기 없이 외부 VMC 도구와 주고받는다(이슈 #161)."""

    def run_main(self, argv):
        seen = {}

        class StopDemo(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                seen.update(input=self.input.name, port=self.port, control=self.control_port,
                            external=self.external, vmc_out=self.vmc_out)
                raise run_demo.DemoError("stop")

        stderr = io.StringIO()
        with mock.patch.object(run_demo, "Demo", StopDemo), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(io.StringIO()), redirect_stderr(stderr):
            code = run_demo.main(argv)
        return code, seen, stderr.getvalue()

    def test_external_launches_no_sender_and_asks_no_fault_control(self):
        demo = make_demo(FakeCli(), input_kind=run_demo.INPUTS["vmc"], port=39539)
        demo.external = True
        popen = mock.Mock(return_value=FakeProcess())
        demo.popen = popen
        with tempfile.TemporaryDirectory() as tmp:
            demo.start_sender(Path(tmp) / "sender.log")
        popen.assert_not_called()
        self.assertIsNone(demo.sender)
        self.assertFalse(demo.check_running())  # 송신기가 없어도 끝내지 않는다
        demo.write_input_request()
        self.assertEqual(run_demo.json.loads(demo.request_path.read_text(encoding="utf-8")),
                         {"input": "vmc", "port": 39539, "controlPort": 0})
        demo.cleanup()
        self.assertFalse(demo.request_path.exists())
        self.assertTrue(any("--external" in line for line in demo.lines))

    def test_main_external_uses_default_or_given_port_and_no_control_port(self):
        code, seen, _ = self.run_main(["--input", "vmc", "--external"])
        self.assertEqual(code, 1)
        self.assertEqual(seen, {"input": "vmc", "port": 39539, "control": 0, "external": True, "vmc_out": None})
        _, seen, _ = self.run_main(["--input", "vmc", "--external", "--port", "39541"])
        self.assertEqual(seen["port"], 39541)

    def test_main_rejects_external_with_senders_options(self):
        for argv in (["--inputs", "bvh,vmc", "--external"], ["--input", "webcam", "--external"],
                     ["--input", "vmc", "--external", "--fault-dropout", "0.1:1"],
                     ["--input", "vmc", "--external", "--control-port", "39601"]):
            code, seen, err = self.run_main(argv)
            self.assertEqual(code, 2, argv)
            self.assertEqual(seen, {}, argv)
            self.assertIn("--external", err, argv)

    def test_external_needs_avatars_only(self):
        with tempfile.TemporaryDirectory() as tmp:
            missing = run_demo.missing_prerequisites(tmp, Path(tmp) / "none.bvh", run_demo.INPUTS["vmc"],
                                                     with_sender=False)
        self.assertIn("아바타 파일", missing[0][0])
        self.assertEqual(len(missing), 1)  # 클립은 보지 않는다

    def test_parse_vmc_out(self):
        self.assertEqual(run_demo.parse_vmc_out("127.0.0.1:39540"), ("127.0.0.1", 39540))
        self.assertEqual(run_demo.parse_vmc_out("39539"), ("127.0.0.1", 39539))
        self.assertEqual(run_demo.parse_vmc_out("192.168.0.20:39539"), ("192.168.0.20", 39539))
        for bad in ("localhost:39540", "127.0.0.1:0", "127.0.0.1:70000", "1.2.3:4", "x"):
            with self.assertRaises(run_demo.DemoError, msg=bad):
                run_demo.parse_vmc_out(bad)

    def test_main_vmc_out_default_does_not_collide_with_stage_vmc_input(self):
        code, seen, _ = self.run_main(["--input", "vmc", "--external", "--vmc-out"])
        self.assertEqual(code, 1)
        self.assertEqual(seen["vmc_out"], ("127.0.0.1", 39540))
        self.assertNotEqual(seen["vmc_out"][1], run_demo.INPUTS["vmc"].port)
        _, seen, _ = self.run_main(["--input", "bvh", "--vmc-out", "39539"])
        self.assertEqual(seen["vmc_out"], ("127.0.0.1", 39539))  # 무대가 VMC로 받지 않으면 39539도 된다

    def test_main_rejects_vmc_out_into_the_stage_vmc_port(self):
        for argv in (["--input", "vmc", "--vmc-out", "39539"], ["--inputs", "bvh,vmc", "--vmc-out", "0.0.0.0:39539"],
                     ["--input", "vmc", "--port", "39541", "--external", "--vmc-out", "127.0.0.1:39541"],
                     ["--vmc-out", "localhost"]):
            code, seen, err = self.run_main(argv)
            self.assertEqual(code, 2, argv)
            self.assertEqual(seen, {}, argv)
            self.assertIn("--vmc-out", err, argv)

    def test_vmc_output_is_attached_by_script_eval_after_ready(self):
        cli = FakeCli()
        answers = ["sending", "open True, frames 60, datagrams 120, largest 1484 bytes, send errors 0, self loop False"]
        original = cli.command

        def command(*args, timeout=60):
            original(*args, timeout=timeout)
            return {"result": answers.pop(0)} if args[:2] == ("script", "eval") else None

        cli.command = command
        demo = make_demo(cli)
        demo.vmc_out = ("127.0.0.1", 39540)
        status = demo.start_vmc_output()
        evals = [c for c in cli.calls if c[:2] == ("script", "eval")]
        self.assertEqual(len(evals), 2)
        code = evals[0][evals[0].index("--code") + 1]
        self.assertIn("AddComponent<VirtualLive.Output.VmcMotionOutput>()", code)
        self.assertIn('output.Host = "127.0.0.1";', code)
        self.assertIn("output.Port = 39540;", code)
        self.assertIn("output.Sending = true;", code)
        self.assertIn("frames 60", status)
        self.assertTrue(any("127.0.0.1:39540" in line for line in demo.lines))

    def test_vmc_output_failure_is_an_error(self):
        cli = FakeCli()
        cli.command = lambda *args, timeout=60: {"result": "no-stage"}
        demo = make_demo(cli)
        demo.vmc_out = ("127.0.0.1", 39540)
        with self.assertRaisesRegex(run_demo.DemoError, "no-stage"):
            demo.start_vmc_output()

    def test_vmc_output_code_names_real_members(self):
        output = (ROOT / "Assets" / "VirtualLive" / "Output" / "VmcMotionOutput.cs").read_text(encoding="utf-8")
        stage = (ROOT / "Assets" / "VirtualLive" / "Stage" / "StageBootstrap.cs").read_text(encoding="utf-8")
        self.assertIn("namespace VirtualLive.Output", output)
        self.assertIn("namespace VirtualLive.Stage", stage)
        self.assertIn("public HumanoidRetargeter Retargeter", stage)
        for member in ("Retargeter", "Host", "Port", "Sending", "IsOpen", "FramesSent", "DatagramsSent",
                       "LargestDatagram", "SendErrorCount", "IsSelfLoop"):
            self.assertRegex(output, rf"public \w+ {member}\b", member)
        self.assertIn("public const int DefaultPort = VmcNames.DefaultPort;", output)
        names = (ROOT / "Assets" / "VirtualLive" / "Input" / "Vmc" / "VmcNames.cs").read_text(encoding="utf-8")
        self.assertIn("namespace VirtualLive.Input.Vmc", names)
        self.assertIn("using VirtualLive.Input.Vmc;", output)
        self.assertIn(f"public const int DefaultPort = {run_demo.INPUTS['vmc'].port};", names)
