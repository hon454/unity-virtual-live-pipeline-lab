"""진행판 이력 되살리기(이슈 #296): 세션 기록에서 호출 뽑기, 수정 다시 적용하기, 끊긴 곳 적기, 탭 상태 읽기."""

import json
import unittest

from board_history import render, replay

SLUG = "board-slug"
OTHER = "other-slug"
TOOL = replay.TOOL_PREFIX


def use(call_id, name, data, kind="assistant"):
    """세션 기록 한 줄: 도구 호출."""
    return json.dumps({"type": kind, "message": {"content": [
        {"type": "tool_use", "id": call_id, "name": name, "input": data}]}}, ensure_ascii=False)


def result(call_id, text, is_error=False):
    """세션 기록 한 줄: 도구 결과."""
    block = {"type": "tool_result", "tool_use_id": call_id, "content": [{"type": "text", "text": text}]}
    if is_error:
        block["is_error"] = True
    return json.dumps({"type": "user", "message": {"content": [block]}}, ensure_ascii=False)


def ok(seq, version, parent=None, slug=SLUG):
    """성공한 게시의 결과 글. 실제 도구처럼 JSON 뒤에 안내 글이 붙는다."""
    body = {"seq": seq, "version": version, "slug": slug, "updated_at": f"2026-12-16T00:00:{seq:02d}Z"}
    if parent:
        body["appliedOver"] = parent
    return json.dumps(body) + "Once this session's watch on this artifact connects, ..."


def page(closed, total, waiting="", running=""):
    return ("<!DOCTYPE html><title>판</title><script>\nconst D = {\n  current: \"M4\",\n  tabs: {\n"
            "    M3: { title: \"앞 마일스톤\", status: \"끝남\", closed: 3, total: 3, waiting: [], running: [] },\n"
            f"    M4: {{\n      title: \"역할 세션\", status: \"진행 중\", closed: {closed}, total: {total},\n"
            f"      waiting: [{waiting}],\n      running: [{running}],\n      issues: [[1,\"a\",\"done\"],[2,\"b\",\"\"]]\n    }}\n"
            "  }\n};\n</script>")


class ReadCalls(unittest.TestCase):
    def test_pairs_calls_with_results_and_keeps_only_the_slug(self):
        lines = [
            use("a", TOOL + "publish_version", {"title": "판", "content": "<p>0</p>"}),
            result("a", ok(1, "v1")),
            use("x", TOOL + "edit_version", {"slug": OTHER, "base_version": "o1", "edits": []}),
            result("x", ok(2, "o2", "o1", slug=OTHER)),
            use("b", TOOL + "edit_version", {"slug": SLUG, "base_version": "v1",
                                             "edits": [{"old_text": "0", "new_text": "1"}]}),
            result("b", ok(2, "v2", "v1")),
            "이 줄은 JSON이 아니다 tool_use",
            json.dumps({"type": "summary", "message": None}),
        ]
        calls = replay.read_calls(lines, SLUG)
        self.assertEqual([c["kind"] for c in calls], ["publish_version", "edit_version"])
        self.assertEqual(calls[0]["result"]["version"], "v1")  # 첫 게시는 입력에 slug가 없어 결과로 가린다
        self.assertEqual(calls[1]["result"]["appliedOver"], "v1")

    def test_failed_and_rejected_calls_have_no_version(self):
        lines = [
            use("a", TOOL + "edit_version", {"slug": SLUG, "base_version": "v1", "edits": []}),
            result("a", "edit_version failed (HTTP 422): edits[0]: old_text was not found in the document"),
            use("b", TOOL + "edit_version", {"slug": SLUG, "base_version": "v0", "edits": []}),
            result("b", ok(9, "v9"), is_error=True),
            use("c", TOOL + "edit_version", {"slug": SLUG, "base_version": "v1", "edits": []}),
        ]
        calls = replay.read_calls(lines, SLUG)
        self.assertEqual([c["result"] for c in calls], [None, None, None])
        self.assertEqual(replay.versions(calls), [])

    def test_repeated_call_line_does_not_drop_the_result(self):
        """기록에는 같은 호출이 요청 사본으로 한 번 더 실린다. 결과 뒤에 와도 결과를 지운 채 덮어쓰지 않는다."""
        call = {"slug": SLUG, "base_version": "v1", "edits": [{"old_text": "0", "new_text": "1"}]}
        lines = [use("b", TOOL + "edit_version", call), result("b", ok(2, "v2", "v1")),
                 use("b", TOOL + "edit_version", call, kind="api-request-blob")]
        calls = replay.read_calls(lines, SLUG)
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0]["result"]["version"], "v2")

    def test_file_publish_takes_content_written_earlier_in_the_same_record(self):
        files = {"slug": SLUG, "base_version": "v1", "files": [{"as": "index.html", "path": "/tmp/board.html"}]}
        heredoc = "cat > /tmp/board.html <<'EOF'\n<p>$HOME 그대로</p>\nEOF\necho ok"
        lines = [use("w", "Bash", {"command": heredoc}), use("f", TOOL + "publish_files", files),
                 result("f", ok(2, "v2", "v1"))]
        self.assertEqual(replay.read_calls(lines, SLUG)[0]["content"], "<p>$HOME 그대로</p>\n")

        lines = [use("w", "Write", {"file_path": "/tmp/board.html", "content": "<p>쓴 글</p>"}),
                 use("f", TOOL + "publish_files", files), result("f", ok(2, "v2", "v1"))]
        self.assertEqual(replay.read_calls(lines, SLUG)[0]["content"], "<p>쓴 글</p>")

    def test_file_publish_content_is_unknown_when_not_recoverable(self):
        files = {"slug": SLUG, "base_version": "v1", "files": [{"as": "index.html", "path": "/tmp/board.html"}]}
        edited = [use("w", "Write", {"file_path": "/tmp/board.html", "content": "<p>쓴 글</p>"}),
                  use("e", "Edit", {"file_path": "/tmp/board.html", "old_string": "쓴", "new_string": "고친"}),
                  use("f", TOOL + "publish_files", files), result("f", ok(2, "v2", "v1"))]
        self.assertIsNone(replay.read_calls(edited, SLUG)[0]["content"])
        unquoted = [use("w", "Bash", {"command": "cat > /tmp/board.html <<EOF\n<p>$HOME</p>\nEOF"}),
                    use("f", TOOL + "publish_files", files), result("f", ok(2, "v2", "v1"))]
        self.assertIsNone(replay.read_calls(unquoted, SLUG)[0]["content"])
        self.assertIsNone(replay.read_calls(unquoted[1:], SLUG)[0]["content"])


class ApplyEdits(unittest.TestCase):
    def test_edits_apply_in_order_on_the_document_as_it_stands(self):
        html = replay.apply_edits("<p>0 / 2</p>", [{"old_text": "0 / 2", "new_text": "1 / 2"},
                                                   {"old_text": "1 / 2", "new_text": "2 / 2"}])
        self.assertEqual(html, "<p>2 / 2</p>")

    def test_old_text_must_occur_exactly_once(self):
        with self.assertRaises(replay.EditError):
            replay.apply_edits("<p>a</p>", [{"old_text": "b", "new_text": "c"}])
        with self.assertRaises(replay.EditError):
            replay.apply_edits("<p>a</p><p>a</p>", [{"old_text": "<p>a</p>", "new_text": ""}])
        with self.assertRaises(replay.EditError):
            replay.apply_edits("<p>a</p>", [{"old_text": "", "new_text": "x"}])

    def test_set_title_rewrites_only_the_title_element(self):
        self.assertEqual(replay.set_title("<title>옛</title><p>옛</p>", "새 & <판>"),
                         "<title>새 &amp; &lt;판&gt;</title><p>옛</p>")


def history(*items):
    return [replay.Version(seq, version, parent, f"t{seq}", kind, payload)
            for seq, version, parent, kind, payload in items]


def edit(old, new):
    return {"edits": [{"old_text": old, "new_text": new}], "title": None}


class Replay(unittest.TestCase):
    def test_versions_sort_by_seq_and_merge_copies_from_forked_records(self):
        first = [use("a", TOOL + "publish_version", {"content": "<p>0</p>"}), result("a", ok(1, "v1"))]
        second = [use("b", TOOL + "edit_version", {"slug": SLUG, "base_version": "v1",
                                                   "edits": [{"old_text": "0", "new_text": "1"}]}),
                  result("b", ok(2, "v2", "v1"))]
        calls = replay.read_calls(second, SLUG) + replay.read_calls(first, SLUG) + replay.read_calls(first, SLUG)
        found = replay.versions(calls)
        self.assertEqual([(v.seq, v.version, v.parent, v.kind) for v in found],
                         [(1, "v1", None, "publish_version"), (2, "v2", "v1", "edit_version")])
        self.assertEqual(replay.replay(found), [])
        self.assertEqual([v.html for v in found], ["<p>0</p>", "<p>1</p>"])

    def test_missing_seq_breaks_until_the_next_full_publish(self):
        found = history((1, "v1", None, replay.PUBLISH, {"content": "<p>0</p>"}),
                        (2, "v2", "v1", replay.EDIT, edit("0", "1")),
                        (4, "v4", "v3", replay.EDIT, edit("2", "3")),
                        (5, "v5", "v4", replay.EDIT, edit("3", "4")),
                        (6, "v6", "v5", replay.FILES, {"content": "<p>9</p>"}),
                        (7, "v7", "v6", replay.EDIT, edit("9", "10")))
        breaks = replay.replay(found)
        self.assertEqual([(b.first_seq, b.last_seq) for b in breaks], [(3, 5)])
        self.assertIn("기록에 없다", breaks[0].reason)
        self.assertEqual([v.html for v in found], ["<p>0</p>", "<p>1</p>", None, None, "<p>9</p>", "<p>10</p>"])

    def test_unapplicable_edit_and_wrong_parent_break_instead_of_guessing(self):
        found = history((1, "v1", None, replay.PUBLISH, {"content": "<p>0</p>"}),
                        (2, "v2", "v1", replay.EDIT, edit("없는 글", "1")),
                        (3, "v3", "v2", replay.EDIT, edit("0", "1")))
        breaks = replay.replay(found)
        self.assertEqual([(b.first_seq, b.last_seq) for b in breaks], [(2, 3)])
        self.assertEqual([v.html for v in found], ["<p>0</p>", None, None])

        found = history((1, "v1", None, replay.PUBLISH, {"content": "<p>0</p>"}),
                        (2, "v2", "다른 판", replay.EDIT, edit("0", "1")))
        breaks = replay.replay(found)
        self.assertEqual([(b.first_seq, b.last_seq) for b in breaks], [(2, 2)])
        self.assertIsNone(found[1].html)

    def test_file_publish_without_content_breaks(self):
        found = history((1, "v1", None, replay.PUBLISH, {"content": "<p>0</p>"}),
                        (2, "v2", "v1", replay.FILES, {"content": None}),
                        (3, "v3", "v2", replay.EDIT, edit("0", "1")))
        breaks = replay.replay(found)
        self.assertEqual([(b.first_seq, b.last_seq) for b in breaks], [(2, 3)])
        self.assertIn("올린 파일", breaks[0].reason)

    def test_record_that_starts_late_is_a_break_from_seq_one(self):
        found = history((3, "v3", "v2", replay.EDIT, edit("0", "1")))
        self.assertEqual([(b.first_seq, b.last_seq) for b in replay.replay(found)], [(1, 3)])


class Tabs(unittest.TestCase):
    def test_summary_counts_progress_decisions_and_sessions(self):
        html = page(3, 5, waiting='{ ref: "#32", title: "플레이테스트 {중괄호]", ask: "돌려 본다" }',
                    running='{ kind: "구현", ref: "#7", title: "a" }, { kind: "검증", ref: "PR #9", title: "b" }')
        self.assertEqual(replay.tab_summary(html, "M4"),
                         {"closed": 3, "total": 5, "waiting": 1, "running": 2, "status": "진행 중"})
        self.assertEqual(replay.tab_summary(html, "M3")["closed"], 3)
        self.assertIsNone(replay.tab_summary(html, "M5"))
        self.assertIsNone(replay.tab_summary("<p>탭이 없던 초기 판</p>", "M4"))

    def test_states_keep_only_versions_where_the_tab_text_changed(self):
        found = history((1, "v1", None, replay.PUBLISH, {"content": "<p>탭 없음</p>"}),
                        (2, "v2", "v1", replay.PUBLISH, {"content": page(0, 2)}),
                        (3, "v3", "v2", replay.PUBLISH, {"content": page(0, 2).replace("앞 마일스톤", "다른 탭만 바뀜")}),
                        (4, "v4", "v3", replay.PUBLISH, {"content": page(1, 2)}),
                        (5, "v5", "v4", replay.FILES, {"content": None}),
                        (6, "v6", "v5", replay.PUBLISH, {"content": page(2, 2)}))
        replay.replay(found)
        states = replay.tab_states(found, "M4")
        self.assertEqual([(item.seq, s["closed"], s["total"]) for item, s in states], [(2, 0, 2), (4, 1, 2), (6, 2, 2)])

    def test_until_done_stops_at_the_first_fully_closed_state(self):
        states = [("a", {"closed": 0, "total": 2}), ("b", {"closed": 2, "total": 2}), ("c", {"closed": 2, "total": 2})]
        self.assertEqual([name for name, _ in render.until_done(states)], ["a", "b"])
        self.assertEqual(len(render.until_done(states[:1])), 1)


class Frames(unittest.TestCase):
    def test_pick_evenly_keeps_both_ends_and_spreads_the_rest(self):
        self.assertEqual(replay.pick_evenly(5, 10), [0, 1, 2, 3, 4])
        self.assertEqual(replay.pick_evenly(11, 6), [0, 2, 4, 6, 8, 10])
        picked = replay.pick_evenly(114, 70)
        self.assertEqual((picked[0], picked[-1], len(picked)), (0, 113, 70))
        self.assertTrue(all(1 <= b - a <= 2 for a, b in zip(picked, picked[1:])))

    def test_pick_evenly_swaps_in_a_kept_index_without_losing_the_ends(self):
        picked = replay.pick_evenly(101, 5, keep=[30])
        self.assertEqual(picked, [0, 30, 50, 75, 100])
        self.assertEqual(replay.pick_evenly(101, 5, keep=[50]), [0, 25, 50, 75, 100])

    def test_frames_file_holds_the_last_frame(self):
        text = render.frames_file(["/w/a.png", "/w/b.png"], 0.12, 1.2)
        self.assertEqual(text.splitlines(), ["ffconcat version 1.0", "file '/w/a.png'", "duration 0.12",
                                             "file '/w/b.png'", "duration 1.2", "file '/w/b.png'"])


if __name__ == "__main__":
    unittest.main()
