"""Photon 클라우드로 가는 UDP에만 지연, 흔들림, 잃음을 건다(macOS, dnctl·pfctl, 이슈 #19 결정 5, 이슈 #188).

    sudo python3 Tools/net_impair.py on wifi      # 프리셋을 건다(이미 걸려 있으면 바꾼다)
    sudo python3 Tools/net_impair.py off          # 이 스크립트가 넣은 것을 모두 거둔다
    sudo python3 Tools/net_impair.py status       # 지금 걸린 규칙과 파이프를 보인다
    python3 Tools/net_impair.py on bad --dry-run  # 돌릴 명령과 규칙만 찍는다(sudo 없이)

- 프리셋: none(흔들림 없이 같은 길만 거친다), lan(20 ms ±5 ms), wifi(50 ms ±20 ms, 1% 잃음),
  bad(150 ms ±50 ms, 5% 잃음). 같은 이름과 숫자를 받는 쪽 흉내(PacketImpairment, run_demo.py
  --receive-impairment)도 쓴다(테스트가 맞춰 본다).
- 대상: 이 맥에서 나가는(out) UDP 중 목적지 포트가 Photon 클라우드 포트인 것만. Photon 문서
  ("TCP and UDP Port Numbers", Realtime 5와 Fusion 2)의 UDP 포트: 네임 서버 5058·27000,
  마스터 서버 5055·27001, 게임 서버 5056·27002. Fusion 2 Shared 모드의 세션 트래픽은 게임 서버를
  거친다. 들어오는 쪽은 건드리지 않는다: 같은 맥의 두 클라이언트에서 포즈는 오퍼레이터 → 클라우드에서
  한 번, 컷은 디렉터 → 클라우드에서 한 번 흔들린다. 그래서 프리셋 숫자가 그대로 한 방향 길의 숫자다.
- 흔들림: macOS의 dummynet 파이프는 고정 지연과 잃음(plr)만 있고 흔들림이 없다. 그래서 지연을
  [지연 - 흔들림, 지연 + 흔들림]에 고르게 나눈 파이프 9개를 만들고, pf 규칙이 패킷마다 그 중 하나를
  같은 확률로 고른다(quick 규칙 i가 남은 패킷 중 1/(9-i)를 가져간다). 지연이 다른 파이프를 거치므로
  실제 길처럼 순서가 바뀔 수 있다. 잃음은 파이프마다 같은 plr이다.
- 기존 규칙을 건드리지 않는다: /etc/pf.conf의 dummynet-anchor "com.apple/*" 아래 이 스크립트의
  앵커(ANCHOR) 하나에만 규칙을 싣고, 파이프는 PIPE_BASE부터 9개 번호만 쓴다. 주 규칙(main ruleset)을
  다시 싣지 않는다. pf를 켤 때는 참조를 하나 늘리고(pfctl -E) 받은 토큰을 STATE_FILE에 두었다가
  off에서 그 토큰만 돌려준다(pfctl -X). 그래서 다른 프로그램이 켠 pf는 그대로 켜져 있다.
- 표시(이슈 #189): on과 off가 성공하면 MARKS_FILE(Logs/net-impair-marks.csv)에 한 줄(wall_time, action,
  preset)을 더한다. wall_time은 Unix 초다. 디렉터의 원격 수치 로그(Logs/net-director.csv)도 같은 시계를
  적으므로 Tools/net_check_table.py가 이 표시로 프리셋 구간을 나눈다. sudo로 돌아도 파일 주인은 sudo를
  부른 사람이다(SUDO_UID). --marks로 다른 파일에, --marks ''로 쓰지 않게 할 수 있다.
- sudo가 필요하다. 에이전트는 돌리지 않는다(이슈 #189에서 사람이 돌린다). --dry-run은 sudo 없이 돈다.
"""

import argparse
import json
import os
import re
import subprocess
import sys
import time
from pathlib import Path

# 이름, 지연(ms), 흔들림(± ms), 잃음(0~1). PacketImpairment.TryGetPreset과 같다.
PRESETS = {
    "none": (0, 0, 0.0),
    "lan": (20, 5, 0.0),
    "wifi": (50, 20, 0.01),
    "bad": (150, 50, 0.05),
}
PRESET_ORDER = ("none", "lan", "wifi", "bad")

# Photon 클라우드 UDP 포트(Photon 문서 "TCP and UDP Port Numbers"): 네임 서버, 마스터 서버, 게임 서버의
# 기본과 다른 번호.
PHOTON_UDP_PORTS = (5055, 5056, 5058, 27000, 27001, 27002)

ANCHOR = "com.apple/virtual-live-net-impair"  # /etc/pf.conf의 dummynet-anchor "com.apple/*" 아래
PIPE_BASE = 39611  # 쓰는 파이프 번호: PIPE_BASE ~ PIPE_BASE + STEPS - 1
STEPS = 9  # 흔들림을 나누는 파이프 수
STATE_FILE = Path("/var/run/virtual-live-net-impair.json")  # pf 참조 토큰과 건 프리셋
ROOT = Path(__file__).resolve().parent.parent
MARKS_FILE = ROOT / "Logs" / "net-impair-marks.csv"  # on·off 표시(net_check_table.py가 읽는다)
MARKS_HEADER = "wall_time,action,preset"


def pipe_numbers():
    return list(range(PIPE_BASE, PIPE_BASE + STEPS))


def pipe_delays(delay, jitter, steps=STEPS):
    """[delay - jitter, delay + jitter]를 steps개로 고르게 나눈 지연(ms, 정수). 흔들림이 없으면 하나."""
    if jitter <= 0:
        return [max(0, int(round(delay)))]
    if steps < 2:
        raise ValueError("steps must be at least 2 when there is jitter")
    low = delay - jitter
    step = 2.0 * jitter / (steps - 1)
    return [max(0, int(round(low + i * step))) for i in range(steps)]


def format_probability(p):
    """pf의 probability 값(%). 소수 셋째 자리까지, 끝의 0은 뺀다."""
    text = f"{p * 100:.3f}".rstrip("0").rstrip(".")
    return f"{text}%"


def ports_text(ports=PHOTON_UDP_PORTS):
    return "{ " + " ".join(str(p) for p in ports) + " }"


def dnctl_commands(preset):
    """프리셋의 파이프를 만드는 dnctl 명령(인자 목록)들."""
    delay, jitter, loss = PRESETS[preset]
    commands = []
    for number, ms in zip(pipe_numbers(), pipe_delays(delay, jitter)):
        cmd = ["dnctl", "pipe", str(number), "config", "delay", str(ms)]
        if loss > 0:
            cmd += ["plr", f"{loss:g}"]
        commands.append(cmd)
    return commands


def pf_rules(preset):
    """앵커에 실을 pf 규칙 문자열. 파이프마다 한 줄, 같은 확률로 고르도록 앞 줄일수록 작은 확률."""
    delay, jitter, _ = PRESETS[preset]
    count = len(pipe_delays(delay, jitter))
    lines = []
    for i, number in enumerate(pipe_numbers()[:count]):
        remaining = count - i
        chance = "" if remaining == 1 else f" probability {format_probability(1.0 / remaining)}"
        lines.append(f"dummynet out quick proto udp from any to any port {ports_text()}{chance} pipe {number}")
    return "\n".join(lines) + "\n"


def on_plan(preset):
    """on이 차례로 할 일: (설명, 명령, 표준 입력) 목록. 먼저 자기 앵커와 파이프를 비운다."""
    plan = [("이 스크립트의 앵커를 비운다", ["pfctl", "-a", ANCHOR, "-F", "dummynet"], None)]
    plan.append(("이 스크립트의 파이프를 지운다", ["dnctl", "pipe", "delete", *map(str, pipe_numbers())], None))
    for cmd in dnctl_commands(preset):
        plan.append((f"파이프 {cmd[2]}: 지연 {cmd[5]} ms", cmd, None))
    plan.append((f"앵커 {ANCHOR}에 규칙을 싣는다", ["pfctl", "-a", ANCHOR, "-f", "-"], pf_rules(preset)))
    plan.append(("pf를 켠다(참조 하나, 토큰을 받아 둔다)", ["pfctl", "-E"], None))
    return plan


def off_plan(token):
    """off가 할 일. 토큰이 있으면 그 pf 참조만 돌려준다."""
    plan = [("이 스크립트의 앵커를 비운다", ["pfctl", "-a", ANCHOR, "-F", "dummynet"], None),
            ("이 스크립트의 파이프를 지운다", ["dnctl", "pipe", "delete", *map(str, pipe_numbers())], None)]
    if token:
        plan.append(("on이 늘린 pf 참조를 돌려준다", ["pfctl", "-X", str(token)], None))
    return plan


def status_plan():
    return [("앵커의 규칙", ["pfctl", "-a", ANCHOR, "-s", "dummynet"], None),
            ("이 스크립트의 파이프", ["dnctl", "pipe", "list", *map(str, pipe_numbers())], None),
            ("pf 참조", ["pfctl", "-s", "References"], None)]


TOKEN_PATTERN = re.compile(r"Token\s*:\s*(\d+)")


def parse_token(text):
    """pfctl -E 출력의 'Token : 123'에서 토큰. 없으면 None."""
    match = TOKEN_PATTERN.search(text or "")
    return match.group(1) if match else None


def anchor_point_present(pf_conf_text):
    """주 규칙에 이 앵커가 걸릴 dummynet-anchor "com.apple/*"가 있는가."""
    return re.search(r'^\s*dummynet-anchor\s+"com\.apple/\*"', pf_conf_text or "", re.MULTILINE) is not None


def show_plan(plan, out):
    for what, cmd, stdin in plan:
        out(f"# {what}")
        line = " ".join(cmd)
        if stdin is not None:
            out(f"{line} <<'EOF'\n{stdin}EOF")
        else:
            out(line)


def read_state(path=STATE_FILE):
    try:
        return json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return {}


def write_state(state, path=STATE_FILE):
    Path(path).write_text(json.dumps(state) + "\n", encoding="utf-8")


def remove_state(path=STATE_FILE):
    try:
        Path(path).unlink()
    except FileNotFoundError:
        pass


def append_mark(path, action, preset, now, owner=None):
    """표시 파일에 'wall_time,action,preset' 한 줄을 더한다. 처음이면 머리 줄도 쓴다.
    owner=(uid, gid)를 주면 새로 만든 폴더와 파일의 주인을 그 사람으로 돌린다(sudo로 돌 때)."""
    path = Path(path)
    made_dir = not path.parent.exists()
    path.parent.mkdir(parents=True, exist_ok=True)
    new = not path.exists() or path.stat().st_size == 0
    with path.open("a", encoding="utf-8") as f:
        if new:
            f.write(MARKS_HEADER + "\n")
        f.write(f"{now:.3f},{action},{preset}\n")
    if owner is not None:
        for target in ([path.parent] if made_dir else []) + [path]:
            try:
                os.chown(target, owner[0], owner[1])
            except OSError:
                pass


def sudo_owner(environ=os.environ):
    """sudo로 돌면 부른 사람의 (uid, gid), 아니면 None."""
    try:
        return int(environ["SUDO_UID"]), int(environ["SUDO_GID"])
    except (KeyError, ValueError):
        return None


def run_plan(plan, run=subprocess.run, out=print, check_last=True, tolerate_first=0):
    """계획을 차례로 돌린다. 앞의 tolerate_first개(비우기)는 실패해도 넘어간다. 마지막 결과를 돌려준다."""
    result = None
    for index, (what, cmd, stdin) in enumerate(plan):
        out(f"# {what}: {' '.join(cmd)}")
        result = run(cmd, input=stdin, capture_output=True, text=True)
        text = ((result.stdout or "") + (result.stderr or "")).strip()
        if text:
            out(text)
        if result.returncode != 0 and index >= tolerate_first:
            raise SystemExit(f"실패했다(종료 코드 {result.returncode}): {' '.join(cmd)}")
    return result


def main(argv=None, run=subprocess.run, out=print, is_root=None, pf_conf=Path("/etc/pf.conf"), state_path=STATE_FILE,
         clock=time.time, environ=os.environ):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = parser.add_subparsers(dest="command", required=True)
    on = sub.add_parser("on", help="프리셋을 건다")
    on.add_argument("preset", choices=PRESET_ORDER)
    on.add_argument("--dry-run", action="store_true", help="돌릴 명령과 규칙만 찍는다")
    on.add_argument("--marks", default=str(MARKS_FILE), help="on·off 표시를 더할 파일('' = 쓰지 않음)")
    off = sub.add_parser("off", help="넣은 것을 모두 거둔다")
    off.add_argument("--dry-run", action="store_true")
    off.add_argument("--marks", default=str(MARKS_FILE), help="on·off 표시를 더할 파일('' = 쓰지 않음)")
    status = sub.add_parser("status", help="지금 걸린 것을 보인다")
    status.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)

    if args.command == "on":
        plan = on_plan(args.preset)
    elif args.command == "off":
        plan = off_plan(read_state(state_path).get("token") if not args.dry_run else "<on이 받아 둔 토큰>")
    else:
        plan = status_plan()

    if args.dry_run:
        if args.command == "on":
            delay, jitter, loss = PRESETS[args.preset]
            out(f"# 프리셋 {args.preset}: 지연 {delay} ms ±{jitter} ms, 잃음 {loss * 100:g}%, "
                f"UDP 목적지 포트 {', '.join(map(str, PHOTON_UDP_PORTS))}, 나가는 쪽만")
        show_plan(plan, out)
        return 0

    if is_root is None:
        is_root = hasattr(os, "geteuid") and os.geteuid() == 0
    if not is_root:
        out("root 권한이 필요하다: sudo python3 Tools/net_impair.py " + " ".join(argv if argv is not None else sys.argv[1:]))
        return 2
    try:
        conf = Path(pf_conf).read_text(encoding="utf-8")
    except OSError:
        conf = ""
    if args.command == "on" and not anchor_point_present(conf):
        out(f'{pf_conf}에 dummynet-anchor "com.apple/*"가 없어 이 앵커의 규칙이 걸리지 않는다. 주 규칙은 고치지 않는다.')
        return 1

    if args.command == "on":
        old = read_state(state_path)
        result = run_plan(plan, run=run, out=out, tolerate_first=2)
        token = parse_token((result.stdout or "") + (result.stderr or ""))
        if old.get("token") and token and old["token"] != token:
            # 이미 걸려 있던 것을 바꿨다. 참조가 둘이 되지 않게 옛 토큰을 돌려준다.
            run(["pfctl", "-X", str(old["token"])], capture_output=True, text=True)
        write_state({"preset": args.preset, "token": token}, state_path)
        mark(args, "on", args.preset, clock, environ, out)
        out(f"걸었다: {args.preset}. 거둘 때: sudo python3 Tools/net_impair.py off")
        return 0
    if args.command == "off":
        run_plan(plan, run=run, out=out, tolerate_first=len(plan))
        remove_state(state_path)
        mark(args, "off", "", clock, environ, out)
        out("거뒀다. 확인: sudo python3 Tools/net_impair.py status")
        return 0
    state = read_state(state_path)
    out(f"# 건 프리셋: {state.get('preset', '없음')}")
    run_plan(plan, run=run, out=out, tolerate_first=len(plan))
    return 0


def mark(args, action, preset, clock, environ, out):
    """표시를 남긴다. 실패해도 규칙은 이미 걸렸거나 거둬졌으니 알리기만 한다."""
    if not args.marks:
        return
    now = clock()
    try:
        append_mark(args.marks, action, preset, now, owner=sudo_owner(environ))
    except OSError as e:
        out(f"표시를 남기지 못했다({args.marks}): {e}. 시각을 적어 둔다: {now:.3f} {action} {preset}")
        return
    out(f"표시: {now:.3f} {action} {preset} → {args.marks}")


if __name__ == "__main__":
    sys.exit(main())
