import io
import json
import socket
import struct
import tempfile
import threading
import time
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from types import SimpleNamespace

import vmc_osc
import vmc_tool_log
import vmc_udp_sender

BONE_NAMES = ("Hips", "Spine", "Chest", "Neck", "Head", "LeftUpperArm", "RightUpperArm")


def frame(seconds, names=BONE_NAMES, with_time=True, limit=vmc_osc.MAX_DATAGRAM):
    bones = [SimpleNamespace(name=n, position=(0.0, 0.1, 0.0), rotation=(0.0, 0.0, 0.0, 1.0)) for n in names]
    messages = vmc_udp_sender.frame_messages(bones, seconds)
    if not with_time:
        messages = [m for m in messages if not m.startswith(vmc_osc.encode_string(vmc_udp_sender.ADDRESS_TIME))]
    return vmc_osc.pack_bundles(messages, limit)


def raw_message(address, tags, payload):
    return vmc_osc.encode_string(address) + vmc_osc.encode_string("," + tags) + payload


class WalkTests(unittest.TestCase):
    def test_reads_bundle_of_known_messages(self):
        messages, bundle = vmc_tool_log.walk(frame(0.5)[0])
        self.assertTrue(bundle)
        addresses = [a for a, _, _ in messages]
        self.assertEqual(addresses[:3], ["/VMC/Ext/OK", "/VMC/Ext/T", "/VMC/Ext/Root/Pos"])
        self.assertEqual(addresses.count("/VMC/Ext/Bone/Pos"), len(BONE_NAMES))
        _, tags, args = messages[2]
        self.assertEqual(tags, "sfffffff")
        self.assertEqual(args[0], "root")

    def test_unknown_tag_keeps_the_rest_of_the_bundle(self):
        odd = raw_message("/VMC/Ext/Odd", "x", b"\x00\x00\x00\x00")
        ok = vmc_osc.encode_message("/VMC/Ext/OK", 1)
        messages, _ = vmc_tool_log.walk(vmc_osc.encode_bundle([odd, ok]))
        self.assertEqual(messages, [("/VMC/Ext/Odd", "x", None), ("/VMC/Ext/OK", "i", (1,))])
        self.assertIsNone(vmc_osc.decode(vmc_osc.encode_bundle([odd, ok])))  # 엄격한 읽기는 번들째 버린다

    def test_reads_wider_osc_types(self):
        payload = struct.pack(">d", 1.5) + struct.pack(">q", 7) + vmc_osc.encode_string("a") \
            + struct.pack(">i", 3) + b"xyz\x00"
        messages, bundle = vmc_tool_log.walk(raw_message("/VMC/Ext/Many", "dhsbTN", payload))
        self.assertFalse(bundle)
        self.assertEqual(messages, [("/VMC/Ext/Many", "dhsbTN", (1.5, 7, "a", b"xyz", True, None))])

    def test_broken_packets(self):
        self.assertEqual(vmc_tool_log.walk(b"junk"), (None, False))
        self.assertEqual(vmc_tool_log.walk(b"#bundle\x00"), (None, True))


class VmcLogTests(unittest.TestCase):
    def test_one_second_of_frames(self):
        log = vmc_tool_log.VmcLog(start=0.0)
        for i in range(30):
            for j, datagram in enumerate(frame(i / 30)):
                log.add(datagram, i / 30 + j * 0.0001)
        record = log.flush(1.0)
        self.assertEqual(record["datagrams"], 30)
        self.assertEqual(record["frames"], 30)
        self.assertAlmostEqual(record["frame_interval_ms"]["mean"], 33.3, places=1)
        self.assertAlmostEqual(record["t_step_ms"]["mean"], 33.3, places=1)
        self.assertTrue(record["has_t"])
        self.assertEqual(record["bone_names"], len(BONE_NAMES))
        self.assertEqual(record["new_bones"], list(BONE_NAMES))
        self.assertEqual(record["addresses"]["/VMC/Ext/Bone/Pos"], 30 * len(BONE_NAMES))
        self.assertEqual(record["addresses"]["/VMC/Ext/OK"], 30)
        self.assertEqual(record["root_pos"], {"name": "root", "values": [0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1.0],
                                              "extra_args": 0})
        # 마지막 프레임은 다음 데이터그램이 와야 닫힌다. 닫힌 29개는 모두 뼈 7개
        self.assertEqual(record["bones_per_frame"], {str(len(BONE_NAMES)): 29})
        nxt = log.flush(2.0)
        self.assertEqual(nxt["datagrams"], 0)
        self.assertEqual(nxt["new_bones"], [])
        summary = log.summary(2.0)
        self.assertEqual(summary["bones_per_frame"], {str(len(BONE_NAMES)): 30})
        self.assertEqual(summary["bone_names"], sorted(BONE_NAMES))
        json.dumps(record), json.dumps(summary)  # 기록할 수 있다

    def test_key_bone_angles(self):
        self.assertEqual(vmc_tool_log.angle_from_identity((0.0, 0.0, 0.0, 1.0)), 0.0)
        self.assertEqual(vmc_tool_log.angle_from_identity((0.0, 0.0, 0.7071068, 0.7071068)), 90.0)
        self.assertEqual(vmc_tool_log.angle_from_identity((0.0, 0.0, 0.0, -2.0)), 0.0)  # 부호와 크기는 보지 않는다
        self.assertIsNone(vmc_tool_log.angle_from_identity((0.0, 0.0, 0.0, 0.0)))
        log = vmc_tool_log.VmcLog(start=0.0)
        for datagram in frame(0.0):
            log.add(datagram, 0.0)
        record = log.flush(1.0)
        self.assertEqual(sorted(record["key_bones"]), ["Head", "Hips", "LeftUpperArm", "RightUpperArm"])
        self.assertEqual(record["key_bones"]["LeftUpperArm"],
                         {"rotation": [0.0, 0.0, 0.0, 1.0], "degrees_from_identity": 0.0})
        self.assertIn("위팔 L/R 0°/0°", vmc_tool_log.short_line(record))

    def test_split_frame_is_one_frame_with_or_without_time(self):
        names = [f"Bone{i:02d}" for i in range(55)]
        for with_time in (True, False):
            log = vmc_tool_log.VmcLog(start=0.0)
            for i in range(3):
                datagrams = frame(i / 30, names, with_time, limit=600)
                self.assertGreater(len(datagrams), 1)
                for j, datagram in enumerate(datagrams):
                    log.add(datagram, i / 30 + j * 0.0005)
            summary = log.summary(1.0)
            self.assertEqual(summary["frames"], 3, with_time)
            self.assertEqual(summary["bones_per_frame"], {"55": 3}, with_time)
            self.assertEqual(summary["has_t"], with_time)
            self.assertEqual(summary["t_step_ms"] is not None, with_time)

    def test_invalid_datagrams_are_counted(self):
        log = vmc_tool_log.VmcLog(start=0.0)
        log.add(b"junk", 0.1)
        record = log.flush(1.0)
        self.assertEqual((record["datagrams"], record["invalid"], record["frames"]), (0, 1, 0))
        self.assertIn("읽지 못함 1", vmc_tool_log.short_line(record))

    def test_short_line_when_nothing_came(self):
        log = vmc_tool_log.VmcLog(start=0.0)
        self.assertIn("받은 것 없음", vmc_tool_log.short_line(log.flush(1.0)))


class RunTests(unittest.TestCase):
    def free_port(self):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.bind(("127.0.0.1", 0))
            return s.getsockname()[1]

    def test_records_and_forwards_over_loopback(self):
        port = self.free_port()
        sink = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sink.bind(("127.0.0.1", 0))
        sink.settimeout(2.0)
        forward = sink.getsockname()

        def send():
            time.sleep(0.2)
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
                for i in range(5):
                    for datagram in frame(i / 30):
                        s.sendto(datagram, ("127.0.0.1", port))
                    time.sleep(1 / 30)

        sender = threading.Thread(target=send)
        sender.start()
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "Logs" / "vmc.jsonl"
            with redirect_stdout(io.StringIO()):
                summary = vmc_tool_log.run("127.0.0.1", port, 1.2, path, forward=forward, interval=0.5)
            sender.join()
            lines = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
        relayed = 0
        try:
            while True:
                sink.recvfrom(65535)
                relayed += 1
                sink.settimeout(0.2)
        except socket.timeout:
            pass
        sink.close()
        self.assertEqual(summary["datagrams"], 5)
        self.assertEqual(summary["frames"], 5)
        self.assertEqual(relayed, 5)
        self.assertTrue(lines[-1]["summary"])
        self.assertGreaterEqual(len(lines), 3)  # 0.5초마다 한 줄과 요약
        self.assertEqual(sum(r["datagrams"] for r in lines[:-1]), 5)

    def test_parse_target(self):
        self.assertEqual(vmc_tool_log.parse_target("127.0.0.1:39541"), ("127.0.0.1", 39541))
        for bad in ("39541", "x:0", "x:y"):
            with self.assertRaises(Exception):
                vmc_tool_log.parse_target(bad)

    def test_windows_match_the_adapter(self):
        state = (Path(vmc_tool_log.ROOT) / "Assets" / "VirtualLive" / "Input" / "Vmc" / "VmcUdpMotionSource.cs") \
            .read_text(encoding="utf-8")
        names = (Path(vmc_tool_log.ROOT) / "Assets" / "VirtualLive" / "Input" / "Vmc" / "VmcNames.cs") \
            .read_text(encoding="utf-8")
        self.assertIn("public const int DefaultPort = VmcNames.DefaultPort;", state)
        self.assertIn(f"public const int DefaultPort = {vmc_tool_log.DEFAULT_PORT};", names)
        self.assertIn(f"DefaultFreshWindow = TimeSpan.FromSeconds({vmc_tool_log.FRESH_WINDOW:g});", state)
        self.assertIn(f"PoseWindow = TimeSpan.FromMilliseconds({vmc_tool_log.POSE_WINDOW * 1000:g});", state)



class CheckGuideTests(unittest.TestCase):
    """이슈 #161 확인 순서표와 두 방향의 단계 안내 대본."""

    DOC = Path(vmc_tool_log.ROOT) / "Docs" / "Guides" / "vmc-tool-check.md"
    SCRIPTS = Path(vmc_tool_log.ROOT) / "Tools" / "demo_scripts"

    def load(self, name):
        import demo_script
        return demo_script, demo_script.load_guide(self.SCRIPTS / name)

    def test_both_directions_have_the_same_steps(self):
        _, into_stage = self.load("vmc-tool-check.json")
        _, out_of_stage = self.load("vmc-out-check.json")
        self.assertEqual(into_stage.inputs, ["vmc"])
        self.assertEqual(out_of_stage.inputs, ["webcam"])
        self.assertEqual([(s.at, s.title, s.human) for s in into_stage.scenes],
                         [(s.at, s.title, s.human) for s in out_of_stage.scenes])
        self.assertIn("T자세", [s.title for s in into_stage.scenes])

    def test_tables_in_the_check_guide(self):
        # python3 Tools/demo_script.py Tools/demo_scripts/vmc-tool-check.json (vmc-out-check.json)
        doc = self.DOC.read_text(encoding="utf-8")
        for name in ("vmc-tool-check.json", "vmc-out-check.json"):
            demo_script, guide = self.load(name)
            self.assertIn(demo_script.scene_table(guide), doc, name)

    def test_check_guide_ports_match_the_tools(self):
        import run_demo
        doc = self.DOC.read_text(encoding="utf-8")
        self.assertIn(f"127.0.0.1:{vmc_tool_log.DEFAULT_PORT}", doc)
        self.assertIn(f"받을 포트 `{run_demo.DEFAULT_VMC_OUT[1]}`(기본)", doc)
        self.assertEqual(run_demo.INPUTS["vmc"].port, vmc_tool_log.DEFAULT_PORT)


if __name__ == "__main__":
    unittest.main()
