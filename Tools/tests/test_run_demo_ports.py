"""run_demo가 띄우기 전에 결함 제어 포트가 비었는지 본다(이슈 #253)."""
import io
import os
import socket
import subprocess
import unittest
from contextlib import redirect_stderr, redirect_stdout
from unittest import mock

import run_demo


def hold_udp_port():
    """127.0.0.1의 빈 UDP 포트를 OS에게 받아 쥔다(데모 포트 39539~39700을 건드리지 않는다)."""
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.bind(("127.0.0.1", 0))
    return sock, sock.getsockname()[1]


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def __call__(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


class PortFreeTests(unittest.TestCase):
    def test_held_port_is_busy_and_free_after_release(self):
        sock, port = hold_udp_port()
        try:
            self.assertFalse(run_demo.port_free(port))
        finally:
            sock.close()
        self.assertTrue(run_demo.port_free(port))

    def test_holder_names_this_process(self):
        sock, port = hold_udp_port()
        self.addCleanup(sock.close)
        try:
            subprocess.run(["lsof", "-v"], capture_output=True, timeout=5)
        except (OSError, subprocess.SubprocessError):
            self.skipTest("lsof가 없다")
        self.assertIn(f"(pid {os.getpid()})", run_demo.port_holder(port))

    def test_holder_unknown_without_lsof(self):
        run = mock.Mock(side_effect=FileNotFoundError("lsof"))
        self.assertIsNone(run_demo.port_holder(39601, run=run))

    def test_holder_parses_lsof_fields(self):
        out = subprocess.CompletedProcess([], 0, stdout="p4242\ncPython\nf5\n", stderr="")
        self.assertEqual(run_demo.port_holder(39601, run=mock.Mock(return_value=out)), "Python(pid 4242)")


class WaitPortsFreeTests(unittest.TestCase):
    def test_free_ports_return_at_once(self):
        clock = FakeClock()
        waiting = mock.Mock()
        busy = run_demo.wait_ports_free([39601, 39602], free=lambda p: True, clock=clock, sleep=clock.sleep,
                                        waiting=waiting)
        self.assertEqual(busy, [])
        self.assertEqual(clock.now, 0.0)
        waiting.assert_not_called()

    def test_waits_until_previous_sender_lets_go(self):
        clock = FakeClock()
        waiting = mock.Mock()
        free = lambda p: p != 39601 or clock.now >= 2.0  # 앞 송신기가 2초 뒤에 놓는다
        busy = run_demo.wait_ports_free([39601, 39602], timeout=5, free=free, clock=clock, sleep=clock.sleep,
                                        waiting=waiting)
        self.assertEqual(busy, [])
        self.assertGreaterEqual(clock.now, 2.0)
        self.assertLess(clock.now, 5.0)
        waiting.assert_called_once_with([39601])

    def test_gives_up_after_timeout_with_busy_ports(self):
        clock = FakeClock()
        busy = run_demo.wait_ports_free([39601, 39602], timeout=5, free=lambda p: p != 39602, clock=clock,
                                        sleep=clock.sleep)
        self.assertEqual(busy, [39602])
        self.assertGreaterEqual(clock.now, 5.0)
        self.assertLess(clock.now, 5.5)

    def test_message_names_port_and_holder(self):
        text = run_demo.busy_ports_message([39601, 39602], timeout=5,
                                           holder=lambda p: "Python(pid 7)" if p == 39601 else None)
        self.assertIn("UDP 39601: Python(pid 7)", text)
        self.assertIn("UDP 39602: 쥔 프로세스를 찾지 못했다", text)
        self.assertIn("아무것도 띄우지 않고", text)


class MainPortCheckTests(unittest.TestCase):
    def run_main(self, argv, wait=0.3):
        launched = []

        class NoLaunch(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                launched.append(self.control_port)
                raise run_demo.DemoError("stop")

        stdout, stderr = io.StringIO(), io.StringIO()
        with mock.patch.object(run_demo, "Demo", NoLaunch), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo, "PORT_WAIT", wait), \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(stdout), redirect_stderr(stderr):
            code = run_demo.main(argv)
        return code, launched, stdout.getvalue(), stderr.getvalue()

    def test_held_control_port_stops_before_anything_launches(self):
        sock, port = hold_udp_port()
        self.addCleanup(sock.close)
        with mock.patch.object(run_demo, "port_holder", return_value="Python(pid 1)"):
            code, launched, out, err = self.run_main(["--control-port", str(port)])
        self.assertEqual(code, 2)
        self.assertEqual(launched, [], "에디터, 송신기, Play 어느 것도 띄우면 안 된다")
        self.assertIn("아직 차 있다", out)
        self.assertIn(f"UDP {port}: Python(pid 1)", err)

    def test_free_control_port_goes_on(self):
        sock, port = hold_udp_port()
        sock.close()  # 받아 둔 번호를 놓아 빈 포트로 쓴다
        code, launched, out, _ = self.run_main(["--control-port", str(port)])
        self.assertEqual(code, 1)  # NoLaunch가 ensure_editor에서 멈춘다
        self.assertEqual(launched, [port])
        self.assertNotIn("아직 차 있다", out)

    def test_every_sender_control_port_is_checked(self):
        seen = []

        def wait(ports, **kwargs):
            seen.extend(ports)
            return []

        with mock.patch.object(run_demo, "wait_ports_free", wait):
            self.run_main(["--inputs", "bvh,webcam,vmc"])
        self.assertEqual(seen, [39601, 39602])  # 추적기에는 결함 제어 포트가 없다

    def test_external_checks_no_port(self):
        seen = []

        def wait(ports, **kwargs):
            seen.extend(ports)
            return []

        with mock.patch.object(run_demo, "wait_ports_free", wait):
            self.run_main(["--input", "vmc", "--external"])
        self.assertEqual(seen, [])


if __name__ == "__main__":
    unittest.main()
