"""run_demo.py --role-session(이슈 #188): 명령줄, 역할 요청 파일, 세션 이름, 디렉터 앱 실행과 정리."""

import io
import json
import random
import re
import tempfile
import time
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
from unittest import mock

import net_impair
import run_demo
from tests.test_run_demo import FakeCli, FakeClock, FakeProcess

# main()까지 가는 테스트가 실제 결함 제어 포트(39601~)에 bind해 보지 않게 한다. 데모가 떠 있어도 깨지지 않는다
# (이슈 #253). 포트 확인 자체는 test_run_demo_ports가 임의의 빈 포트로 본다.
_PORT_CHECK = mock.patch.object(run_demo, "wait_ports_free", lambda ports, **kwargs: [])


def setUpModule():
    _PORT_CHECK.start()


def tearDownModule():
    _PORT_CHECK.stop()


ROOT = Path(run_demo.__file__).resolve().parent.parent


def make_role_demo(cli=None, session="stage-1", impairment=None, root="/work/project"):
    clock = FakeClock()
    lines = []
    logs = Path(tempfile.mkdtemp()) / "Logs"
    demo = run_demo.Demo(cli or FakeCli(play_mode="playing"), root, ROOT / "x.bvh", 39600, False,
                         out=lines.append, clock=clock, sleep=clock.sleep,
                         request_path=logs / "demo-input.json", role_session=session,
                         role_request_path=logs / "demo-role.json", impairment=impairment)
    demo.lines = lines
    return demo


class SessionNameTests(unittest.TestCase):
    def test_new_name_has_time_and_random_part_and_is_valid(self):
        now = time.strptime("2026-12-17 15:30:12", "%Y-%m-%d %H:%M:%S")
        name = run_demo.new_session_name(now, random.Random(1))
        self.assertRegex(name, r"^vl-20261217-153012-[0-9a-f]{4}$")
        self.assertTrue(run_demo.valid_session_name(name))

    def test_new_names_differ_per_run(self):
        names = {run_demo.new_session_name() for _ in range(20)}
        self.assertGreater(len(names), 1)

    def test_validity_matches_role_session_request(self):
        self.assertTrue(run_demo.valid_session_name("a"))
        self.assertTrue(run_demo.valid_session_name("x" * 64))
        for bad in ("", "x" * 65, "two words", "탭", "a\tb"):
            self.assertFalse(run_demo.valid_session_name(bad), bad)
        source = (ROOT / "Assets/VirtualLive/Network/RoleSessionRequest.cs").read_text(encoding="utf-8")
        self.assertIn(f"MaxSessionNameLength = {run_demo.MAX_SESSION_NAME};", source)
        self.assertIn("c < 0x21 || c > 0x7E", source)

    def test_argument_names_match_role_session_request(self):
        source = (ROOT / "Assets/VirtualLive/Network/RoleSessionRequest.cs").read_text(encoding="utf-8")
        self.assertIn(f'RoleArgument = "{run_demo.ROLE_ARGUMENT}"', source)
        self.assertIn(f'SessionArgument = "{run_demo.SESSION_ARGUMENT}"', source)
        self.assertIn(f'ImpairmentArgument = "{run_demo.IMPAIRMENT_ARGUMENT}"', source)
        self.assertIn(f'FileName = "{run_demo.ROLE_REQUEST.name}"', source)
        layout = (ROOT / "Assets/VirtualLive/Stage/StageLayout.cs").read_text(encoding="utf-8")
        self.assertIn(f'AvatarDirectoryArgument = "{run_demo.AVATAR_DIRECTORY_ARGUMENT}"', layout)

    def test_presets_match_packet_impairment_and_net_impair(self):
        self.assertEqual(run_demo.IMPAIRMENT_PRESETS, net_impair.PRESET_ORDER)
        source = (ROOT / "Assets/VirtualLive/Network/PacketImpairment.cs").read_text(encoding="utf-8")
        for name, (delay, jitter, loss) in net_impair.PRESETS.items():
            self.assertIn(f'= "{name}";', source)
            if name == "none":
                continue
            const = {"lan": "PresetLan", "wifi": "PresetWifi", "bad": "PresetBad"}[name]
            body = re.search(r"\b" + const + r", StringComparison\.OrdinalIgnoreCase\)\)\s*\{(.*?)\}", source, re.S)
            self.assertIsNotNone(body, name)
            self.assertIn(f"delay = {delay / 1000:.3f}; jitter = {jitter / 1000:.3f}; loss = {loss:g};", body.group(1))


class RoleRequestTests(unittest.TestCase):
    def test_writes_operator_request_with_the_session(self):
        demo = make_role_demo(session="stage-1")
        demo.write_role_request()
        self.assertEqual(json.loads(demo.role_request_path.read_text(encoding="utf-8")),
                         {"role": "operator", "session": "stage-1"})

    def test_request_carries_the_receive_impairment(self):
        demo = make_role_demo(impairment="wifi")
        demo.write_role_request()
        request = json.loads(demo.role_request_path.read_text(encoding="utf-8"))
        self.assertEqual(request["impairment"], "wifi")

    def test_plain_run_removes_a_stale_role_request(self):
        demo = make_role_demo(session=None)
        demo.role_request_path.parent.mkdir(parents=True)
        demo.role_request_path.write_text('{"role": "operator", "session": "old"}')
        demo.write_role_request()
        self.assertFalse(demo.role_request_path.exists())

    def test_cleanup_removes_the_role_request(self):
        demo = make_role_demo()
        demo.write_role_request()
        demo.cleanup()
        self.assertFalse(demo.role_request_path.exists())


class DirectorTests(unittest.TestCase):
    def test_director_command(self):
        cmd = run_demo.director_command("/work/p", "stage-1", "bad")
        self.assertEqual(cmd[0], "/work/p/Builds/macOS/VirtualLive.app/Contents/MacOS/VirtualLive")
        self.assertEqual(cmd[cmd.index("-avatarDirectory") + 1], "/work/p/Assets/Avatars/Downloaded")
        self.assertEqual(cmd[cmd.index("--role") + 1], "director")
        self.assertEqual(cmd[cmd.index("--session") + 1], "stage-1")
        self.assertEqual(cmd[cmd.index("--impairment") + 1], "bad")
        self.assertEqual(cmd[cmd.index("-screen-fullscreen") + 1], "0")
        self.assertEqual(cmd[cmd.index("-screen-width") + 1], "2560")  # 이슈 #250
        self.assertEqual(cmd[cmd.index("-screen-height") + 1], "1440")
        self.assertEqual(cmd[-2:], ["-logFile", "/work/p/Logs/demo-director.log"])
        self.assertNotIn("--impairment", run_demo.director_command("/work/p", "s"))
        self.assertEqual(cmd[cmd.index("--net-log") + 1], "/work/p/Logs/net-director.csv")  # 이슈 #189

    def test_start_director_in_its_own_session_and_stop_it_on_cleanup(self):
        demo = make_role_demo(root=tempfile.mkdtemp(), impairment="lan")
        process = FakeProcess()
        process.terminate = lambda: setattr(process, "returncode", -15)
        demo.popen = mock.Mock(return_value=process)
        demo.start_director()
        cmd = demo.popen.call_args.args[0]
        self.assertEqual(cmd[cmd.index("--session") + 1], "stage-1")
        self.assertTrue(demo.popen.call_args.kwargs["start_new_session"])
        self.assertIn("받는 쪽 흉내 lan", demo.lines[-1])
        demo.cleanup()
        self.assertEqual(process.returncode, -15)
        self.assertIsNone(demo.director)

    def test_watch_ends_when_the_director_app_closes(self):
        demo = make_role_demo()
        demo.sender = FakeProcess()
        demo.director = FakeProcess(exit_after_polls=2)
        demo.watch()
        self.assertIn("디렉터 앱", demo.stop_reason)

    def test_missing_build_names_the_build_command(self):
        root = Path(tempfile.mkdtemp())
        what, command = run_demo.missing_director_build(root)
        self.assertIn("Builds/macOS/VirtualLive.app", what)
        self.assertIn("VirtualLive.Editor.PlayerBuild.BuildMac", command)
        exe = root / run_demo.DIRECTOR_EXE_REL
        exe.parent.mkdir(parents=True)
        exe.write_bytes(b"x")
        self.assertIsNone(run_demo.missing_director_build(root))

    def test_build_command_matches_environment_doc(self):
        env = (ROOT / "Docs/Environment.md").read_text(encoding="utf-8")
        self.assertIn(run_demo.BUILD_MAC.split("  (")[0], env)


class MainTests(unittest.TestCase):
    def run_main(self, argv, build=True):
        seen = {}

        class StopDemo(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                seen.update(session=self.role_session, impairment=self.impairment, input=self.input.name)
                raise run_demo.DemoError("stop")

        root = Path(tempfile.mkdtemp())
        if build:
            exe = root / run_demo.DIRECTOR_EXE_REL
            exe.parent.mkdir(parents=True)
            exe.write_bytes(b"x")
        out, err = io.StringIO(), io.StringIO()
        with mock.patch.object(run_demo, "ROOT", root), \
                mock.patch.object(run_demo, "Demo", StopDemo), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity") as find, \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(out), redirect_stderr(err):
            code = run_demo.main(argv)
        return code, seen, err.getvalue(), find

    def test_role_session_with_a_named_session_and_impairment(self):
        code, seen, _, _ = self.run_main(["--role-session", "--session", "stage-1", "--receive-impairment", "wifi"])
        self.assertEqual(code, 1)  # StopDemo가 멈춘다
        self.assertEqual(seen, {"session": "stage-1", "impairment": "wifi", "input": "bvh"})

    def test_role_session_makes_a_new_session_name(self):
        _, first, _, _ = self.run_main(["--role-session"])
        self.assertRegex(first["session"], r"^vl-\d{8}-\d{6}-[0-9a-f]{4}$")
        self.assertIsNone(first["impairment"])

    def test_plain_run_has_no_role_session(self):
        _, seen, _, _ = self.run_main([])
        self.assertIsNone(seen["session"])

    def test_session_options_need_role_session(self):
        for argv in (["--session", "x"], ["--receive-impairment", "lan"]):
            code, seen, err, find = self.run_main(argv)
            self.assertEqual(code, 2, argv)
            self.assertIn("--role-session", err)
            find.assert_not_called()

    def test_bad_session_name_is_refused(self):
        code, _, err, find = self.run_main(["--role-session", "--session", "two words"])
        self.assertEqual(code, 2)
        self.assertIn("세션 이름", err)
        find.assert_not_called()

    def test_unknown_preset_is_refused(self):
        with redirect_stderr(io.StringIO()):
            with self.assertRaises(SystemExit):
                run_demo.main(["--role-session", "--receive-impairment", "awful"])

    def test_without_a_build_it_prints_the_build_command_and_stops(self):
        code, seen, err, find = self.run_main(["--role-session"], build=False)
        self.assertEqual(code, 2)
        self.assertEqual(seen, {})
        self.assertIn("PlayerBuild.BuildMac", err)
        find.assert_not_called()


class FlowTests(unittest.TestCase):
    def test_director_starts_after_the_stage_is_ready(self):
        order = []

        class RecordingDemo(run_demo.Demo):
            def ensure_editor(self, t): order.append("editor")
            def start_sender(self, p): order.append("sender")
            def write_input_request(self): order.append("input request")
            def write_role_request(self): order.append(("role request", self.role_session))
            def enter_play(self): order.append("play"); return 0, None
            def wait_stage_ready(self, c, s): order.append("ready")
            def start_director(self): order.append("director")
            def watch(self, d): order.append("watch")
            def cleanup(self): order.append("cleanup")

        root = Path(tempfile.mkdtemp())
        exe = root / run_demo.DIRECTOR_EXE_REL
        exe.parent.mkdir(parents=True)
        exe.write_bytes(b"x")
        with mock.patch.object(run_demo, "ROOT", root), \
                mock.patch.object(run_demo, "Demo", RecordingDemo), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(io.StringIO()):
            code = run_demo.main(["--role-session", "--session", "s1"])
        self.assertEqual(code, 0)
        self.assertEqual(order, ["editor", "sender", "input request", ("role request", "s1"), "play", "ready",
                                 "director", "watch", "cleanup"])


if __name__ == "__main__":
    unittest.main()
