"""실행 중인 송신기의 결함(끊김, 가림, 떨림)을 켜고 끄는 제어 입력(#94).

송신기(bvh_udp_sender.py --control-port P)가 127.0.0.1:P에서 UDP 데이터그램 하나에 ASCII 명령 한 줄을
받고, 같은 주소로 지금 상태 한 줄을 돌려준다. 운영자 콘솔(Unity, FaultSection)이 이 포트에 말한다.

    요청  vlfc1 status
          vlfc1 set dropout 1        (종류: dropout, occlusion, jitter. 1 켜기, 0 끄기)
    응답  vlfc1 state dropout=1 occlusion=0 jitter=1 seq=1234
          vlfc1 error <이유>

seq는 다음에 만들 프레임의 시퀀스다. 송신기는 프레임을 만들기 직전에만 제어 입력을 읽으므로(poll),
켜고 끄기는 늘 프레임 경계에서 일어난다. 그래서 같은 시드에서 같은 시퀀스에 켜고 끄면 결과가 같다
(sender_faults.py "켜고 끄기"). 적용한 변경은 결함 로그에 {"type": "control", ...} 줄로 남는다.

결함 종류마다 단계가 하나 이상 있어야 켤 수 있다. 제어 입력을 켜면 명령줄에서 주지 않은 종류도 아래 기본
세기(DEFAULT_*, make_fault_recordings.py의 결함 비교와 같은 세기)로 만들어 두고 꺼 둔 채 시작한다.
명령줄에서 준 종류는 그 세기로 켠 채 시작한다. 한 종류에 단계가 여럿이면(가림 묶음 둘 등) 함께 켜고 끈다.

제어 입력을 UDP로 고른 이유: 송신기가 이미 UDP로 말하고, 표준 라이브러리만으로 블록하지 않고 읽을 수
있어 프레임 일정을 흔들지 않는다. 데이터그램 하나가 명령 하나라 경계를 따로 나눌 필요가 없다. 응답이
없으면 "송신기가 응답하지 않음"으로 보면 되므로 연결 상태를 따로 들고 있지 않는다. 127.0.0.1에만 묶어
다른 기기에서는 켜고 끌 수 없다.
"""

import socket
import sys

import sender_faults

PROTOCOL = "vlfc1"
KINDS = ("dropout", "occlusion", "jitter")
DEFAULT_PORT = 39601  # 데이터 포트(39600) 다음. 운영자 콘솔의 기본값과 같다
MAX_DATAGRAM = 512

# 명령줄에서 주지 않은 종류를 켤 때 쓰는 세기. make_fault_recordings.py의 기본(#64, #65, #76, #77의 기록)과 같다.
DEFAULT_DROPOUT = "0.05:1.0"
DEFAULT_OCCLUSION = "left-arm:0.15:1.5"
DEFAULT_JITTER = "all:3:0.3:2.0"


def with_defaults(dropout, occlusions, jitters):
    """명령줄 결함 옵션에 빠진 종류를 기본 세기로 채운다.

    (dropout, occlusions, jitters, 처음에 켜진 종류의 집합)을 돌려준다. 앞 셋은 sender_faults.build_stages의
    인자다. rate나 세기가 0인 옵션은 build_stages가 빼므로 주지 않은 것으로 친다.
    """
    given = set()
    if dropout and dropout[0] > 0:
        given.add("dropout")
    else:
        dropout = sender_faults.parse_dropout(DEFAULT_DROPOUT)
    occlusions = [o for o in occlusions if o[2] > 0]
    if occlusions:
        given.add("occlusion")
    else:
        occlusions = [sender_faults.parse_occlusion(DEFAULT_OCCLUSION)]
    jitters = [j for j in jitters if j[2] > 0 and (j[3] is None or j[3] > 0)]
    if jitters:
        given.add("jitter")
    else:
        jitters = [sender_faults.parse_jitter(DEFAULT_JITTER)]
    return dropout, occlusions, jitters, given


class FaultSwitch:
    """결함 단계를 종류별로 켜고 끈다. 바뀐 것은 결함 로그에 남긴다."""

    def __init__(self, stages, log=None):
        self.stages = {kind: [s for s in stages if s.kind == kind] for kind in KINDS}
        self.log = log

    def available(self, kind):
        return bool(self.stages.get(kind))

    def enabled(self, kind):
        stages = self.stages.get(kind)
        return bool(stages) and all(s.enabled for s in stages)

    def set(self, kind, on, sequence):
        """kind를 켜거나 끈다. 바뀌었으면 True. sequence는 이 상태로 만들 첫 프레임의 시퀀스다."""
        stages = self.stages.get(kind)
        if not stages:
            raise ValueError(f"no {kind} stage")
        if all(s.enabled == on for s in stages):
            return False
        for s in stages:
            s.enabled = on
        if self.log:
            self.log.control(kind, on, sequence)
        return True

    def state(self):
        """{종류: 켜짐 여부}. 단계가 없는 종류는 빠진다."""
        return {kind: self.enabled(kind) for kind in KINDS if self.available(kind)}

    def handle(self, text, sequence):
        """명령 한 줄을 적용하고 응답 한 줄을 돌려준다. 잘못된 명령은 error 응답이고 예외가 아니다."""
        parts = text.strip().split()
        if not parts or parts[0] != PROTOCOL:
            return f"{PROTOCOL} error expected '{PROTOCOL} status' or '{PROTOCOL} set KIND 0|1'"
        if parts[1:] == ["status"]:
            return self.reply(sequence)
        if len(parts) == 4 and parts[1] == "set" and parts[2] in KINDS and parts[3] in ("0", "1"):
            if not self.available(parts[2]):
                return f"{PROTOCOL} error no {parts[2]} stage"
            self.set(parts[2], parts[3] == "1", sequence)
            return self.reply(sequence)
        return f"{PROTOCOL} error bad command"

    def reply(self, sequence):
        state = " ".join(f"{kind}={int(on)}" for kind, on in self.state().items())
        return f"{PROTOCOL} state {state} seq={sequence}"


class ControlServer:
    """127.0.0.1:port에서 제어 명령을 받는다. poll은 블록하지 않고 쌓인 명령을 모두 처리한다."""

    def __init__(self, switch, port, host="127.0.0.1"):
        self.switch = switch
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            self.sock.bind((host, port))
        except OSError:
            self.sock.close()
            raise
        self.sock.setblocking(False)
        self.address = self.sock.getsockname()

    def poll(self, sequence):
        """쌓인 명령을 처리하고 응답한다. sequence는 다음에 만들 프레임의 시퀀스다. 처리한 명령 수를 돌려준다."""
        handled = 0
        while True:
            try:
                data, address = self.sock.recvfrom(MAX_DATAGRAM)
            except (BlockingIOError, InterruptedError):
                return handled
            except OSError as e:  # 다른 오류도 송신을 멈추지 않는다
                print(f"control receive failed: {e}", file=sys.stderr)
                return handled
            reply = self.switch.handle(data.decode("ascii", "replace"), sequence)
            handled += 1
            try:
                self.sock.sendto(reply.encode("ascii"), address)
            except OSError as e:
                print(f"control reply failed: {e}", file=sys.stderr)

    def close(self):
        self.sock.close()
