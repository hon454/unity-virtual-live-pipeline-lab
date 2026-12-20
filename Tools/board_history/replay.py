"""진행판 아티팩트의 수정 이력을 세션 기록에서 뽑아 다시 적용한다(이슈 #296).

조정 세션은 진행판(claude.ai 아티팩트 하나)을 게시 도구로 고친다. 그 호출과 결과가 로컬 세션 기록(JSONL, 한 줄에
메시지 하나)에 남는다. 이 모듈은 그 가운데 진행판 호출만 뽑아, 성공한 것을 순번대로 다시 적용해 판마다의 페이지를
되살린다. 표준 라이브러리만 쓴다(테스트가 시스템 python3으로 돈다). 그리는 것은 render.py다.

- 호출 셋을 본다. publish_version은 페이지 전체, edit_version은 (old_text, new_text) 목록, publish_files는 디스크의
  파일을 올린다. publish_files는 내용이 호출에 없어서, 같은 세션 기록에서 그 경로를 마지막으로 쓴 Write 호출이나
  따옴표 heredoc(`cat > 경로 <<'EOF'`)에서 찾는다.
- 성공한 호출의 결과에는 순번(seq), 판 번호(version), 바로 앞 판(appliedOver)이 있다. 실패했거나 거절된 호출은
  결과에 판 번호가 없어 빠진다.
- 다시 적용할 때 edit_version의 old_text는 그때의 페이지에 정확히 한 번 있어야 한다(도구의 규칙과 같다).
- 내용을 지어내지 않는다. 순번이 비거나, 앞 판이 맞지 않거나, 수정이 적용되지 않거나, 올린 파일의 내용을 찾지
  못하면 거기서 사슬이 끊긴 것으로 적고, 다음 전체 게시가 나올 때까지의 판은 되살리지 않는다.
"""

import json
import re
from pathlib import Path

TOOL_PREFIX = "mcp__claude-artifacts__"
PUBLISH, EDIT, FILES = "publish_version", "edit_version", "publish_files"
KINDS = (PUBLISH, EDIT, FILES)
ENTRY = "index.html"

_HEREDOC = r"cat\s*>\s*{path}\s*<<\s*(['\"])(\w+)\1\n(.*?)\n\2(?:\n|$)"
_TITLE = re.compile(r"(<title>)(.*?)(</title>)", re.S)


class EditError(ValueError):
    """수정 하나가 지금 페이지에 적용되지 않는다."""


class Version:
    """성공한 게시 하나. html은 되살렸을 때만 있다."""

    def __init__(self, seq, version, parent, at, kind, payload):
        self.seq = seq
        self.version = version
        self.parent = parent
        self.at = at  # 결과의 updated_at(UTC, ISO 8601)
        self.kind = kind
        self.payload = payload  # PUBLISH: {"content"}, EDIT: {"edits", "title"?}, FILES: {"content" 또는 None}
        self.html = None

    def __repr__(self):
        return f"Version({self.seq}, {self.version!r}, {self.kind})"


class Break:
    """사슬이 끊긴 곳. first_seq부터 last_seq까지를 되살리지 못했다."""

    def __init__(self, first_seq, reason):
        self.first_seq = first_seq
        self.last_seq = first_seq
        self.reason = reason

    def __repr__(self):
        return f"Break({self.first_seq}~{self.last_seq}, {self.reason!r})"


def _blocks(line):
    """기록 한 줄의 content 블록들. 메시지가 아니거나 JSON이 아니면 빈 목록."""
    try:
        content = (json.loads(line).get("message") or {}).get("content")
    except (ValueError, AttributeError):
        return []
    return [b for b in content if isinstance(b, dict)] if isinstance(content, list) else []


def _text(content):
    if isinstance(content, list):
        return "".join(part.get("text", "") for part in content if isinstance(part, dict))
    return content or ""


def _leading_json(text):
    """결과 글 앞의 JSON 객체. 도구가 JSON 뒤에 안내 글을 붙여 보내서 앞부분만 읽는다. 없으면 None."""
    try:
        value, _ = json.JSONDecoder().raw_decode(text.lstrip())
    except ValueError:
        return None
    return value if isinstance(value, dict) else None


def heredoc_content(command, path):
    """셸 명령이 따옴표 heredoc으로 path에 쓴 글. 없으면 None. 따옴표가 없는 heredoc은 셸이 바꿔 쓰므로 믿지 않는다."""
    found = None
    for match in re.finditer(_HEREDOC.format(path=re.escape(path)), command, re.S):
        found = match.group(3) + "\n"
    return found


def read_calls(lines, slug):
    """세션 기록 하나의 줄들에서 slug 아티팩트의 호출을 뽑는다: [{"kind", "input", "result", "content"}].

    result는 결과 글 앞의 JSON(성공이면 seq, version이 있다)이거나 None이다. publish_files 호출에는 그때까지 같은
    기록에서 올린 경로에 마지막으로 쓴 글을 content로 붙인다(못 찾으면 None). 첫 게시는 입력에 slug가 없어서 결과의
    slug로 가린다.
    """
    written = {}  # 경로 → 마지막으로 쓴 글(None이면 쓴 뒤에 Edit로 고쳐서 알 수 없음)
    calls = {}
    order = []
    for line in lines:
        if "tool_use" not in line and "tool_result" not in line:
            continue
        for block in _blocks(line):
            kind = block.get("type")
            name = block.get("name", "")
            data = block.get("input") or {}
            if kind == "tool_use" and name == "Write" and "file_path" in data:
                written[data["file_path"]] = data.get("content")
            elif kind == "tool_use" and name == "Edit" and data.get("file_path") in written:
                written[data["file_path"]] = None
            elif kind == "tool_use" and name == "Bash" and "<<" in data.get("command", ""):
                for path in re.findall(r"cat\s*>\s*(\S+)\s*<<", data["command"]):
                    written[path] = heredoc_content(data["command"], path)
            elif kind == "tool_use" and name.startswith(TOOL_PREFIX) and name[len(TOOL_PREFIX):] in KINDS:
                if block.get("id") in calls:
                    continue  # 같은 호출이 기록에 다시 실린 줄(요청 사본)이다. 처음 것과 그 결과를 지킨다
                call = {"kind": name[len(TOOL_PREFIX):], "input": data, "result": None, "content": None}
                if call["kind"] == FILES:
                    entry = [f.get("path") for f in data.get("files", []) if f.get("as") == ENTRY]
                    call["content"] = written.get(entry[0]) if entry else None
                calls[block.get("id")] = call
                order.append(block.get("id"))
            elif kind == "tool_result" and block.get("tool_use_id") in calls:
                if not block.get("is_error"):
                    calls[block["tool_use_id"]]["result"] = _leading_json(_text(block.get("content")))
    out = []
    for call_id in order:
        call = calls[call_id]
        if (call["input"].get("slug") or (call["result"] or {}).get("slug")) == slug:
            out.append(call)
    return out


def versions(calls):
    """성공한 호출을 순번대로: [Version]. 결과에 판 번호가 없는 호출(실패, 거절)은 뺀다. 같은 판이 두 번 나오면 하나만."""
    found = {}
    for call in calls:
        result = call["result"] or {}
        if "version" not in result or "seq" not in result:
            continue
        if call["kind"] == PUBLISH:
            payload = {"content": call["input"].get("content")}
        elif call["kind"] == EDIT:
            payload = {"edits": call["input"].get("edits", []), "title": call["input"].get("title")}
        else:
            payload = {"content": call["content"]}
        found[result["seq"]] = Version(result["seq"], result["version"], result.get("appliedOver"),
                                       result.get("updated_at"), call["kind"], payload)
    return [found[seq] for seq in sorted(found)]


def apply_edits(html, edits):
    """수정 목록을 차례로 적용한 페이지. old_text가 그때의 페이지에 정확히 한 번 있지 않으면 EditError."""
    for index, edit in enumerate(edits):
        count = html.count(edit["old_text"]) if edit["old_text"] else 0
        if count != 1:
            raise EditError(f"edits[{index}]: old_text가 {count}번 나온다(한 번이어야 한다)")
        html = html.replace(edit["old_text"], edit["new_text"])
    return html


def set_title(html, title):
    """<title>의 글을 바꾼다(edit_version의 title). 글에 든 &, <, >는 문자 참조로 적는다."""
    safe = title.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
    return _TITLE.sub(lambda m: m.group(1) + safe + m.group(3), html, count=1)


def replay(history):
    """순번대로 다시 적용해 판마다 html을 채운다. 끊긴 곳의 목록을 돌려준다: [Break].

    끊긴 뒤의 판은 다음 전체 게시(publish_version, 내용을 찾은 publish_files)가 나올 때까지 html이 None이다.
    """
    breaks = []
    html = None
    previous = None

    def lost(seq, reason):
        if breaks and breaks[-1].last_seq == seq - 1:
            breaks[-1].last_seq = seq  # 이어진 끊김은 한 구간으로 적는다
        else:
            breaks.append(Break(seq, reason))

    for item in history:
        expected = 1 if previous is None else previous.seq + 1
        if item.seq != expected:
            gap = Break(expected, f"순번 {expected}~{item.seq - 1}의 호출이 기록에 없다")
            gap.last_seq = item.seq - 1
            breaks.append(gap)
            html = None
        full = item.payload.get("content") if item.kind in (PUBLISH, FILES) else None
        if full is not None:
            html = full  # 전체 게시는 앞이 끊겼어도 그 판부터 다시 잇는다
        elif item.kind == FILES:
            html = None
            lost(item.seq, "올린 파일의 내용이 기록에 없다")
        elif html is None:
            lost(item.seq, "앞 판을 되살리지 못했다")
        elif item.parent != previous.version:
            html = None
            lost(item.seq, f"앞 판이 {item.parent}인데 되살린 판은 {previous.version}이다")
        else:
            try:
                html = apply_edits(html, item.payload["edits"])
                if item.payload.get("title"):
                    html = set_title(html, item.payload["title"])
            except EditError as error:
                html = None
                lost(item.seq, str(error))
        item.html = html
        previous = item
    return breaks


def _closing(text, start):
    """text[start]의 여는 괄호에 맞는 닫는 괄호의 자리. 따옴표 글 안의 괄호는 세지 않는다. 없으면 -1."""
    depth = 0
    quote = None
    index = start
    while index < len(text):
        char = text[index]
        if quote:
            if char == "\\":
                index += 1
            elif char == quote:
                quote = None
        elif char in "\"'`":
            quote = char
        elif char in "{[":
            depth += 1
        elif char in "}]":
            depth -= 1
            if depth == 0:
                return index
        index += 1
    return -1


def tab_block(html, tab):
    """페이지의 상태 객체(`const D = {... tabs: {...}}`)에서 탭 하나의 `{...}` 글. 그 탭이 없으면 None.

    상태는 JSON이 아니라 JS 객체 글이라(키에 따옴표가 없다) 읽어 들이지 않고 괄호만 맞춘다.
    """
    data = (html or "").find("const D = {")
    tabs = html.find("tabs: {", data) if data >= 0 else -1
    if tabs < 0:
        return None
    start = tabs + len("tabs: ")
    end = _closing(html, start)
    match = re.search(r'(?:\{|,|\n)\s*"?%s"?: \{' % re.escape(tab), html[start:end + 1])
    if not match:
        return None
    opening = start + match.end() - 1
    return html[opening:_closing(html, opening) + 1]


def _items(block, key):
    """탭 글에서 `key: [...]` 목록의 항목 수(맨 위 단계의 객체나 배열). 목록이 없으면 0."""
    match = re.search(r"\b%s: \[" % re.escape(key), block)
    if not match:
        return 0
    start = match.end() - 1
    inner = block[start + 1:_closing(block, start)]
    count = 0
    index = 0
    while index < len(inner):
        if inner[index] in "{[":
            count += 1
            index = _closing(inner, index)
            if index < 0:
                break
        index += 1
    return count


def tab_summary(html, tab):
    """탭의 진행 수와 목록 길이: {"closed", "total", "waiting", "running", "status"}. 그 탭이 없으면 None."""
    block = tab_block(html, tab)
    if block is None:
        return None
    closed = re.search(r"\bclosed: (\d+)", block)
    total = re.search(r"\btotal: (\d+)", block)
    status = re.search(r'\bstatus: "((?:[^"\\]|\\.)*)"', block)
    return {"closed": int(closed.group(1)) if closed else None, "total": int(total.group(1)) if total else None,
            "waiting": _items(block, "waiting"), "running": _items(block, "running"),
            "status": status.group(1) if status else None}


def tab_states(history, tab):
    """탭의 글이 바뀐 판만 순서대로: [(Version, 요약)]. 되살리지 못한 판과 그 탭이 없던 판은 건너뛴다."""
    states = []
    last = None
    for item in history:
        block = tab_block(item.html, tab) if item.html else None
        if block is None or block == last:
            continue
        states.append((item, tab_summary(item.html, tab)))
        last = block
    return states


def pick_evenly(count, frames, keep=()):
    """0..count-1에서 frames개를 고르게 고른 자리(처음과 끝은 늘 든다). keep의 자리는 가장 가까운 것과 바꿔 넣는다."""
    if count <= frames:
        return list(range(count))
    if frames < 2:
        return [count - 1]
    picked = [round(i * (count - 1) / (frames - 1)) for i in range(frames)]
    for index in keep:
        if index not in picked:
            nearest = min(range(1, frames - 1), key=lambda i: abs(picked[i] - index))
            picked[nearest] = index
    return sorted(set(picked))


def load(record_dir, slug):
    """폴더의 세션 기록(*.jsonl)을 모두 읽어 순번대로의 판 목록을 만든다. 기록이 커서 한 줄씩 읽는다."""
    calls = []
    for path in sorted(Path(record_dir).glob("*.jsonl")):
        with open(path, encoding="utf-8") as lines:
            calls += read_calls(lines, slug)
    return versions(calls)
