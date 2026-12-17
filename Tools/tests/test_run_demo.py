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
        }
        for name, kind in run_demo.INPUTS.items():
            self.assertTrue(kind.sender.is_file(), kind.sender)
            text = adapters[name].read_text(encoding="utf-8")
            self.assertRegex(text, rf"DefaultPort = {kind.port};", name)

    def test_main_passes_input_and_its_default_port(self):
        seen = {}

        class StopDemo(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                seen["input"] = self.input.name
                seen["port"] = self.port
                raise run_demo.DemoError("stop")

        for argv, expected in [([], ("bvh", 39600)), (["--input", "mvn"], ("mvn", 9763)),
                               (["--input", "mvn", "--port", "9800"], ("mvn", 9800)),
                               (["--input", "vmc"], ("vmc", 39539))]:
            with mock.patch.object(run_demo, "Demo", StopDemo), \
                    mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                    mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                    mock.patch.object(run_demo.signal, "signal"), \
                    redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
                self.assertEqual(run_demo.main(argv), 1)
            self.assertEqual((seen["input"], seen["port"]), expected, argv)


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
