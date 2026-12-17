"""net_impair.py(이슈 #188): 만드는 dnctl 명령과 pf 규칙 문자열. 실제로 걸지 않는다(sudo 없음)."""

import io
import json
import shutil
import subprocess
import tempfile
import unittest
from unittest import mock
from contextlib import redirect_stdout
from pathlib import Path

import net_impair


class Result:
    def __init__(self, returncode=0, stdout="", stderr=""):
        self.returncode = returncode
        self.stdout = stdout
        self.stderr = stderr


class FakeRun:
    """subprocess.run 대역. 부른 명령과 표준 입력을 남긴다. pfctl -E에는 토큰을 준다."""

    def __init__(self, token="1234567890", fail=()):
        self.calls = []
        self.token = token
        self.fail = set(fail)

    def __call__(self, cmd, input=None, capture_output=True, text=True):
        self.calls.append((list(cmd), input))
        if " ".join(cmd) in self.fail:
            return Result(1, "", "no such pipe")
        if cmd[:2] == ["pfctl", "-E"]:
            return Result(0, "", f"pf enabled\nToken : {self.token}\n")
        return Result(0)


class PresetTests(unittest.TestCase):
    def test_presets_are_the_issue_numbers(self):
        self.assertEqual(net_impair.PRESETS, {
            "none": (0, 0, 0.0), "lan": (20, 5, 0.0), "wifi": (50, 20, 0.01), "bad": (150, 50, 0.05)})
        self.assertEqual(set(net_impair.PRESET_ORDER), set(net_impair.PRESETS))

    def test_photon_ports(self):
        # Photon 문서 "TCP and UDP Port Numbers"의 UDP: 네임 5058·27000, 마스터 5055·27001, 게임 5056·27002
        self.assertEqual(sorted(net_impair.PHOTON_UDP_PORTS), [5055, 5056, 5058, 27000, 27001, 27002])

    def test_pipe_delays_spread_evenly_over_the_jitter(self):
        self.assertEqual(net_impair.pipe_delays(50, 20), [30, 35, 40, 45, 50, 55, 60, 65, 70])
        self.assertEqual(net_impair.pipe_delays(150, 50, steps=5), [100, 125, 150, 175, 200])
        self.assertEqual(net_impair.pipe_delays(0, 0), [0])
        self.assertEqual(net_impair.pipe_delays(20, 5)[0], 15)
        self.assertEqual(net_impair.pipe_delays(20, 5)[-1], 25)
        delays = net_impair.pipe_delays(20, 5)
        self.assertAlmostEqual(sum(delays) / len(delays), 20, delta=0.5)


class DnctlTests(unittest.TestCase):
    def test_wifi_pipes(self):
        commands = net_impair.dnctl_commands("wifi")
        self.assertEqual(len(commands), 9)
        self.assertEqual(commands[0], ["dnctl", "pipe", "39611", "config", "delay", "30", "plr", "0.01"])
        self.assertEqual(commands[-1], ["dnctl", "pipe", "39619", "config", "delay", "70", "plr", "0.01"])

    def test_lan_has_no_loss_and_none_is_one_plain_pipe(self):
        self.assertTrue(all("plr" not in c for c in net_impair.dnctl_commands("lan")))
        self.assertEqual(net_impair.dnctl_commands("none"), [["dnctl", "pipe", "39611", "config", "delay", "0"]])

    def test_bad_pipes(self):
        commands = net_impair.dnctl_commands("bad")
        self.assertEqual([c[5] for c in commands], ["100", "112", "125", "138", "150", "162", "175", "188", "200"])
        self.assertTrue(all(c[-2:] == ["plr", "0.05"] for c in commands))


class PfRuleTests(unittest.TestCase):
    def test_wifi_rules_pick_each_pipe_with_the_same_chance(self):
        rules = net_impair.pf_rules("wifi").splitlines()
        ports = "{ 5055 5056 5058 27000 27001 27002 }"
        self.assertEqual(rules[0], f"dummynet out quick proto udp from any to any port {ports} probability 11.111% pipe 39611")
        self.assertEqual(rules[1], f"dummynet out quick proto udp from any to any port {ports} probability 12.5% pipe 39612")
        self.assertEqual(rules[7], f"dummynet out quick proto udp from any to any port {ports} probability 50% pipe 39618")
        self.assertEqual(rules[8], f"dummynet out quick proto udp from any to any port {ports} pipe 39619")
        # 앞 규칙을 지나친 패킷 중 1/(남은 수)를 가져가므로 파이프마다 1/9
        chance, left = [], 1.0
        for i in range(9):
            p = 1.0 / (9 - i)
            chance.append(left * p)
            left *= 1 - p
        for c in chance:
            self.assertAlmostEqual(c, 1 / 9)

    def test_rules_only_touch_outgoing_udp_to_photon_ports(self):
        for preset in net_impair.PRESET_ORDER:
            for line in net_impair.pf_rules(preset).splitlines():
                self.assertTrue(line.startswith("dummynet out quick proto udp from any to any port { 5055 "), line)
                self.assertNotIn(" in ", line)

    def test_none_is_a_single_rule(self):
        self.assertEqual(net_impair.pf_rules("none"),
                         "dummynet out quick proto udp from any to any port { 5055 5056 5058 27000 27001 27002 } pipe 39611\n")

    @unittest.skipUnless(shutil.which("pfctl"), "pfctl이 없다(macOS 밖)")
    def test_pfctl_parses_the_rules_without_loading(self):
        # -n은 읽고 검사만 하고 싣지 않는다. root 없이 돈다.
        for preset in net_impair.PRESET_ORDER:
            with tempfile.NamedTemporaryFile("w", suffix=".conf", delete=False) as f:
                f.write(net_impair.pf_rules(preset))
            proc = subprocess.run(["pfctl", "-n", "-f", f.name], capture_output=True, text=True)
            Path(f.name).unlink()
            self.assertEqual(proc.returncode, 0, proc.stderr)


class PlanTests(unittest.TestCase):
    def test_on_clears_its_own_anchor_and_pipes_first_then_loads_and_enables(self):
        plan = net_impair.on_plan("lan")
        commands = [cmd for _, cmd, _ in plan]
        self.assertEqual(commands[0], ["pfctl", "-a", "com.apple/virtual-live-net-impair", "-F", "dummynet"])
        self.assertEqual(commands[1][:3], ["dnctl", "pipe", "delete"])
        self.assertEqual(commands[-2], ["pfctl", "-a", "com.apple/virtual-live-net-impair", "-f", "-"])
        self.assertEqual(plan[-2][2], net_impair.pf_rules("lan"))
        self.assertEqual(commands[-1], ["pfctl", "-E"])

    def test_never_touches_the_main_ruleset_or_other_pipes(self):
        for plan in (net_impair.on_plan("bad"), net_impair.off_plan("7"), net_impair.status_plan()):
            for _, cmd, _ in plan:
                if cmd[0] == "pfctl" and cmd[1] not in ("-E", "-X", "-s"):
                    self.assertEqual(cmd[1:3], ["-a", net_impair.ANCHOR], cmd)
                if cmd[0] == "pfctl" and cmd[1] == "-s":
                    self.assertEqual(cmd[2], "References")
                if cmd[0] == "dnctl":
                    numbers = [int(x) for x in cmd if x.isdigit() and int(x) > 1000]
                    self.assertTrue(all(n in net_impair.pipe_numbers() for n in numbers), cmd)
                self.assertNotIn("flush", cmd)
                self.assertNotIn("-d", cmd)

    def test_off_releases_only_its_own_reference(self):
        commands = [cmd for _, cmd, _ in net_impair.off_plan("99")]
        self.assertEqual(commands[-1], ["pfctl", "-X", "99"])
        self.assertNotIn(["pfctl", "-X", "99"], [cmd for _, cmd, _ in net_impair.off_plan(None)])

    def test_token_parse(self):
        self.assertEqual(net_impair.parse_token("No ALTQ support in kernel\npf enabled\nToken : 1734\n"), "1734")
        self.assertIsNone(net_impair.parse_token("pf enabled"))

    def test_anchor_point(self):
        self.assertTrue(net_impair.anchor_point_present('scrub-anchor "com.apple/*"\ndummynet-anchor "com.apple/*"\n'))
        self.assertFalse(net_impair.anchor_point_present('anchor "com.apple/*"\n'))


class MainTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.state = self.tmp / "state.json"
        self.marks = self.tmp / "Logs" / "marks.csv"
        self.conf = self.tmp / "pf.conf"
        self.conf.write_text('dummynet-anchor "com.apple/*"\nanchor "com.apple/*"\n')

    def main(self, argv, run=None, root=True):
        lines = []
        run = run or FakeRun()
        if argv and argv[0] in ("on", "off") and not any(x.startswith("--marks") for x in argv):
            argv = argv + ["--marks", str(self.marks)]
        code = net_impair.main(argv, run=run, out=lines.append, is_root=root, pf_conf=self.conf, state_path=self.state,
                               clock=lambda: 1700000000.5, environ={})
        return code, run, "\n".join(lines)

    def test_dry_run_prints_commands_and_runs_nothing(self):
        run = FakeRun()
        code, _, text = self.main(["on", "wifi", "--dry-run"], run=run, root=False)
        self.assertEqual(code, 0)
        self.assertEqual(run.calls, [])
        self.assertIn("dnctl pipe 39611 config delay 30 plr 0.01", text)
        self.assertIn("pfctl -a com.apple/virtual-live-net-impair -f - <<'EOF'", text)
        self.assertIn("probability 11.111% pipe 39611", text)

    def test_needs_root(self):
        code, run, text = self.main(["on", "lan"], root=False)
        self.assertEqual(code, 2)
        self.assertEqual(run.calls, [])
        self.assertIn("sudo", text)

    def test_refuses_when_the_anchor_point_is_missing(self):
        self.conf.write_text('anchor "com.apple/*"\n')
        code, run, _ = self.main(["on", "lan"])
        self.assertEqual(code, 1)
        self.assertEqual(run.calls, [])

    def test_on_then_off_puts_back_everything(self):
        run = FakeRun(fail={"dnctl pipe delete " + " ".join(map(str, net_impair.pipe_numbers()))})
        code, run, _ = self.main(["on", "bad"], run=run)
        self.assertEqual(code, 0, "the first clean-up may fail (nothing there yet)")
        self.assertEqual(json.loads(self.state.read_text()), {"preset": "bad", "token": "1234567890"})
        loaded = [stdin for cmd, stdin in run.calls if cmd[-2:] == ["-f", "-"]]
        self.assertEqual(loaded, [net_impair.pf_rules("bad")])

        code, run, _ = self.main(["off"])
        self.assertEqual(code, 0)
        commands = [cmd for cmd, _ in run.calls]
        self.assertIn(["pfctl", "-a", net_impair.ANCHOR, "-F", "dummynet"], commands)
        self.assertIn(["dnctl", "pipe", "delete", *map(str, net_impair.pipe_numbers())], commands)
        self.assertIn(["pfctl", "-X", "1234567890"], commands)
        self.assertFalse(self.state.exists())

    def test_on_twice_releases_the_old_reference(self):
        self.main(["on", "lan"], run=FakeRun(token="1"))
        code, run, _ = self.main(["on", "wifi"], run=FakeRun(token="2"))
        self.assertEqual(code, 0)
        self.assertIn(["pfctl", "-X", "1"], [cmd for cmd, _ in run.calls])
        self.assertEqual(json.loads(self.state.read_text())["token"], "2")

    def test_status_shows_anchor_pipes_and_references(self):
        code, run, text = self.main(["status"])
        self.assertEqual(code, 0)
        self.assertEqual([cmd[:3] for cmd, _ in run.calls],
                         [["pfctl", "-a", net_impair.ANCHOR], ["dnctl", "pipe", "list"], ["pfctl", "-s", "References"]])
        self.assertIn("건 프리셋: 없음", text)

    def test_a_failing_step_after_the_clean_up_stops_on(self):
        run = FakeRun(fail={"pfctl -E"})
        with self.assertRaises(SystemExit):
            self.main(["on", "lan"], run=run)
        self.assertFalse(self.state.exists())


class MarkTests(unittest.TestCase):
    """이슈 #189: on·off가 성공하면 표시 파일에 한 줄을 더한다. dry-run과 status, 실패는 남기지 않는다."""

    setUp = MainTests.setUp
    main = MainTests.main

    def test_on_and_off_leave_marks(self):
        self.main(["on", "wifi"])
        self.main(["on", "bad"])
        _, _, text = self.main(["off"])
        self.assertEqual(self.marks.read_text().splitlines(), [
            "wall_time,action,preset",
            "1700000000.500,on,wifi",
            "1700000000.500,on,bad",
            "1700000000.500,off,",
        ])
        self.assertIn("표시: 1700000000.500 off", text)

    def test_dry_run_status_and_refusals_leave_no_mark(self):
        self.main(["on", "wifi", "--dry-run"], root=False)
        self.main(["status"])
        self.main(["on", "lan"], root=False)  # root 아님
        self.conf.write_text("")
        self.main(["on", "lan"])  # 앵커 자리가 없다
        self.assertFalse(self.marks.exists())

    def test_empty_marks_option_writes_nothing(self):
        self.main(["on", "lan", "--marks", ""])
        self.assertFalse(self.marks.exists())
        self.assertFalse((self.tmp / "Logs").exists())

    def test_unwritable_marks_only_warn(self):
        blocker = self.tmp / "file"
        blocker.write_text("x")
        code, _, text = self.main(["on", "lan", "--marks", str(blocker / "marks.csv")])
        self.assertEqual(code, 0)
        self.assertIn("표시를 남기지 못했다", text)
        self.assertIn("1700000000.500 on lan", text)

    def test_sudo_owner(self):
        self.assertEqual(net_impair.sudo_owner({"SUDO_UID": "501", "SUDO_GID": "20"}), (501, 20))
        self.assertIsNone(net_impair.sudo_owner({}))
        self.assertIsNone(net_impair.sudo_owner({"SUDO_UID": "x", "SUDO_GID": "20"}))

    def test_append_mark_gives_new_files_to_the_sudo_user(self):
        calls = []
        with mock.patch.object(net_impair.os, "chown", lambda p, u, g: calls.append((Path(p), u, g))):
            net_impair.append_mark(self.marks, "on", "lan", 5.0, owner=(501, 20))
        self.assertEqual(calls, [(self.marks.parent, 501, 20), (self.marks, 501, 20)])

    def test_default_marks_file_is_under_logs(self):
        self.assertEqual(net_impair.MARKS_FILE, Path(net_impair.__file__).resolve().parent.parent / "Logs" / "net-impair-marks.csv")


if __name__ == "__main__":
    unittest.main()
