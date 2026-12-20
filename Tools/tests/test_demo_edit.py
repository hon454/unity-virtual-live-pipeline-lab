"""시연 편집의 시간표(이슈 #256): 대본에서 장면·단계 만들기, 영상 시각, ffmpeg 필터."""

import json
import re
import unittest
from pathlib import Path

import demo_script
from demo_edit import timeline

TOOLS = Path(__file__).resolve().parent.parent
M5 = TOOLS / "demo_scripts/m5.json"
M5_CAPTIONS = TOOLS / "demo_edit/m5_captions.json"

# 사람이 승인한 M5 편집본(이슈 #259 테이크 1)의 단계: (시작, 끝, 글, 종류). 대본과 자막 파일에서 같게 나와야 한다.
APPROVED_STEPS = [
    [(0, 5, "입력 bvh", None), (5, 11, "디렉터 컷 → TwoShot", None), (11, 16, "디렉터 컷 → LowAngle", None)],
    [(16, 22, "입력 bvh → mvn", None), (22, 30, "디렉터 컷 → Wide", None)],
    [(30, 36, "입력 mvn → vmc", None), (36, 44, "디렉터 컷 → LowAngle", None)],
    [(44, 64, "입력 vmc → webcam · 오른쪽 위는 추적 결과", None)],
    [(64, 66, "녹화 안무(bvh)로 돌아온다", None), (66, 68, "메우기 끔", None),
     (68, 78, "전 · 메우기 끔 + 끊김·가림", "before"), (78, 86, "후 · 메우기 켬 + 끊김·가림", "after"),
     (86, 90, "끊김·가림 뺌", None)],
    [(90, 91, "디렉터 컷 → TwoShot", None), (91, 92, "떨림 필터 끔", None),
     (92, 100, "전 · 떨림 필터 끔 + 떨림", "before"), (100, 107, "후 · 떨림 필터 켬 + 떨림", "after"),
     (107, 110, "떨림 뺌", None)],
    [(110, 111, "디렉터 컷 → Wide", None), (111, 117, "대기 자세 켬", None),
     (117, 122, "대기 자세 끔 · 춤으로 돌아온다", None)],
    [(122, 124, "디렉터 앱이 컷을 쥔다", None), (124, 130, "디렉터 컷 → LowAngle", None),
     (130, 136, "디렉터 컷 → TwoShot", None), (136, 142, "디렉터 컷 → Wide", None),
     (142, 146, "디렉터 컷 → LowAngle", None), (146, 150, "디렉터 컷 → Wide", None)],
]


def _script(data):
    return demo_script.parse(data)


class M5CaptionTests(unittest.TestCase):
    def setUp(self):
        self.script = demo_script.load(M5)
        self.captions = timeline.build_captions(self.script, timeline.load_captions(M5_CAPTIONS))

    def test_steps_match_the_approved_edit(self):
        got = [[(s.start, s.end, s.label, s.kind) for s in c.steps] for c in self.captions]
        self.assertEqual(got, APPROVED_STEPS)

    def test_scenes_follow_the_script(self):
        self.assertEqual([(c.at, c.end) for c in self.captions], [(s.at, s.end) for s in self.script.scenes])
        self.assertEqual(self.captions[4].title, "끊김과 가림 · 메우기 전후")

    def test_steps_cover_each_scene_without_gaps(self):
        for cap in self.captions:
            self.assertEqual(cap.steps[0].start, cap.at)
            self.assertEqual(cap.steps[-1].end, cap.end)
            for a, b in zip(cap.steps, cap.steps[1:]):
                self.assertEqual(a.end, b.start)

    def test_webcam_span(self):
        self.assertEqual(timeline.webcam_span(self.script), (44, 64))

    def test_filter_graph_matches_the_approved_edit(self):
        # 승인본: 원본 4.45초부터 151초, 대본 0초 = 원본 4.95초
        lead = timeline.lead(4.45, 4.95)
        self.assertEqual(lead, 0.5)
        graph = timeline.filter_graph(self.captions, 150, lead, 151, (44, 64))
        enables = re.findall(r"\[(\d+):v\]overlay=0:0:enable='between\(t,([\d.]+),([\d.]+)\)'", graph)
        caps = [(int(i), float(a), float(b)) for i, a, b in enables if int(i) >= 5]
        self.assertEqual(len(caps), 27)
        self.assertEqual(caps[0], (5, 0.5, 5.5))
        self.assertEqual(caps[9], (14, 66.5, 68.5))
        self.assertEqual(caps[11], (16, 78.5, 86.5))
        self.assertEqual(caps[-1], (31, 146.5, 152.0))
        self.assertIn("overlay=x='660+1240*(t-0.5)/150-3':y=690:enable='gte(t,0.5)'", graph)
        self.assertIn("[p][4:v]overlay=x=1518:y=48:enable='between(t,44.5,64.5)':eof_action=pass[w]", graph)
        self.assertTrue(graph.endswith("format=yuv420p[out]"))


class StepRuleTests(unittest.TestCase):
    def _steps(self, actions, length=20):
        data = {"title": "t", "length": length, "scenes": [{"at": 0, "title": "장면", "screen": "화면", "actions": actions}]}
        return [(s.start, s.end, s.label, s.kind) for s in timeline.build_captions(_script(data))[0].steps]

    def test_cut_right_after_input_joins_the_input_step(self):
        steps = self._steps([{"at": 0, "input": "bvh"}, {"at": 1, "cut": "Wide"}, {"at": 5, "cut": "TwoShot"}])
        self.assertEqual(steps, [(0, 5, "입력 bvh · 디렉터 컷 → Wide", None), (5, 20, "디렉터 컷 → TwoShot", None)])

    def test_fault_with_cleanup_on_is_not_before(self):
        steps = self._steps([{"at": 0, "input": "bvh"}, {"at": 4, "fault": "jitter", "on": True},
                             {"at": 8, "fault": "jitter", "on": False}])
        self.assertEqual(steps[1], (4, 8, "떨림 넣음", None))
        self.assertEqual(steps[2], (8, 20, "떨림 뺌", None))

    def test_cleanup_on_without_fault_is_plain(self):
        steps = self._steps([{"at": 0, "input": "bvh"}, {"at": 2, "cleanup": "clean", "on": False},
                             {"at": 4, "cleanup": "clean", "on": True}])
        self.assertEqual([s[2] for s in steps[1:]], ["메우기 끔", "메우기 켬"])

    def test_caption_step_must_be_a_step_start(self):
        data = {"title": "t", "length": 10, "scenes": [{"at": 0, "title": "장면", "screen": "화면",
                                                        "actions": [{"at": 0, "input": "bvh"}]}]}
        with self.assertRaises(ValueError):
            timeline.build_captions(_script(data), {"0": {"steps": {"3": "x"}}})
        with self.assertRaises(ValueError):
            timeline.build_captions(_script(data), {"5": {"title": "x"}})


class TimeTests(unittest.TestCase):
    def test_video_time(self):
        self.assertEqual(timeline.video_time(44, timeline.lead(4.45, 4.95)), 44.5)

    def test_two_webcam_spans_are_refused(self):
        data = {"title": "t", "length": 30, "scenes": [{"at": 0, "title": "장면", "screen": "화면", "actions": [
            {"at": 0, "input": "webcam"}, {"at": 10, "input": "bvh"}, {"at": 20, "input": "webcam"}]}]}
        with self.assertRaises(ValueError):
            timeline.webcam_span(_script(data))

    def test_no_webcam_graph_ends_plain(self):
        data = {"title": "t", "length": 10, "scenes": [{"at": 0, "title": "장면", "screen": "화면",
                                                        "actions": [{"at": 0, "input": "bvh"}]}]}
        script = _script(data)
        self.assertIsNone(timeline.webcam_span(script))
        graph = timeline.filter_graph(timeline.build_captions(script), 10, 0.5, 11, None)
        self.assertTrue(graph.endswith("[p]format=yuv420p[out]"))


if __name__ == "__main__":
    unittest.main()
