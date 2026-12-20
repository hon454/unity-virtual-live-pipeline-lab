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


class FakeSocket:
    """port_free가 bind해 보는 소켓. 실제 포트를 건드리지 않는다."""

    def __init__(self, error=None):
        self.error = error
        self.bound = None
        self.closed = False

    def bind(self, address):
        self.bound = address
        if self.error is not None:
            raise self.error

    def close(self):
        self.closed = True


class PortFreeTests(unittest.TestCase):
    def test_held_port_is_busy(self):
        sock, port = hold_udp_port()
        self.addCleanup(sock.close)
        self.assertFalse(run_demo.port_free(port))

    def test_bindable_port_is_free_and_the_probe_closes(self):
        # 닫은 임시 포트가 비어 있다고 가정하지 않는다: 그 사이 다른 프로세스가 같은 번호를 받을 수 있다.
        probe = FakeSocket()
        with mock.patch.object(run_demo.socket, "socket", return_value=probe) as make:
            self.assertTrue(run_demo.port_free(39601))
        make.assert_called_once_with(socket.AF_INET, socket.SOCK_DGRAM)
        self.assertEqual(probe.bound, ("127.0.0.1", 39601))
        self.assertTrue(probe.closed)

    def test_bind_error_is_busy_and_the_probe_closes(self):
        probe = FakeSocket(OSError(48, "Address already in use"))
        with mock.patch.object(run_demo.socket, "socket", return_value=probe):
            self.assertFalse(run_demo.port_free(39601))
        self.assertTrue(probe.closed)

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
    """main이 결함 제어 포트를 기다리는 흐름. 포트 상태와 시계를 가짜로 주어 실제 소켓과 실제 대기에 기대지 않는다."""

    def run_main(self, argv, free=lambda port: True):
        launched = []
        clock = FakeClock()
        seen = []
        real_wait = run_demo.wait_ports_free

        class NoLaunch(run_demo.Demo):
            def ensure_editor(self, open_timeout):
                launched.append(self.control_port)
                raise run_demo.DemoError("stop")

        def wait(ports, **kwargs):
            seen.extend(ports)
            return real_wait(ports, free=free, clock=clock, sleep=clock.sleep, **kwargs)

        stdout, stderr = io.StringIO(), io.StringIO()
        with mock.patch.object(run_demo, "Demo", NoLaunch), \
                mock.patch.object(run_demo, "missing_prerequisites", return_value=[]), \
                mock.patch.object(run_demo, "find_unity_cli", return_value="unity"), \
                mock.patch.object(run_demo, "wait_ports_free", wait), \
                mock.patch.object(run_demo.signal, "signal"), \
                redirect_stdout(stdout), redirect_stderr(stderr):
            code = run_demo.main(argv)
        return code, launched, seen, clock.now, stdout.getvalue(), stderr.getvalue()

    def test_held_control_port_stops_before_anything_launches(self):
        port = 39651
        with mock.patch.object(run_demo, "port_holder", return_value="Python(pid 1)"):
            code, launched, seen, waited, out, err = self.run_main(["--control-port", str(port)],
                                                                   free=lambda p: p != port)
        self.assertEqual(code, 2)
        self.assertEqual(seen, [port])
        self.assertGreaterEqual(waited, run_demo.PORT_WAIT, "제한 시간까지 기다린 뒤 멈춘다")
        self.assertEqual(launched, [], "에디터, 송신기, Play 어느 것도 띄우면 안 된다")
        self.assertIn("아직 차 있다", out)
        self.assertIn(f"UDP {port}: Python(pid 1)", err)

    def test_free_control_port_goes_on(self):
        port = 39651
        code, launched, seen, waited, out, _ = self.run_main(["--control-port", str(port)])
        self.assertEqual(code, 1)  # NoLaunch가 ensure_editor에서 멈춘다
        self.assertEqual(seen, [port])
        self.assertEqual(waited, 0.0)
        self.assertEqual(launched, [port])
        self.assertNotIn("아직 차 있다", out)

    def test_port_freed_while_waiting_goes_on(self):
        port = 39651
        checks = []

        def free(p):
            checks.append(p)
            return len(checks) > 3  # 앞 송신기가 세 번째 확인 뒤에 놓는다

        code, launched, _, waited, out, _ = self.run_main(["--control-port", str(port)], free=free)
        self.assertEqual(code, 1)
        self.assertEqual(launched, [port])
        self.assertGreater(waited, 0.0)
        self.assertLess(waited, run_demo.PORT_WAIT)
        self.assertIn("아직 차 있다", out)

    def test_every_sender_control_port_is_checked(self):
        _, _, seen, _, _, _ = self.run_main(["--inputs", "bvh,webcam,vmc"])
        self.assertEqual(seen, [39601, 39602])  # 추적기에는 결함 제어 포트가 없다

    def test_external_checks_no_port(self):
        _, _, seen, _, _, _ = self.run_main(["--input", "vmc", "--external"])
        self.assertEqual(seen, [])


if __name__ == "__main__":
    unittest.main()
