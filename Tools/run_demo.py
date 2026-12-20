"""명령 하나로 데모를 띄운다: 송신기(BVH, MVN, VMC 형식)를 백그라운드로 켜고, 이 프로젝트를 연 Unity
에디터에서 데모 장면(Assets/Scenes/Stage.unity)을 열어 Play 모드로 들어간다.

    python3 Tools/run_demo.py                  # Ctrl+C로 끝낸다
    python3 Tools/run_demo.py --input mvn      # MVN 형식 송신기(UDP 9763)와 무대의 MVN 입력
    python3 Tools/run_demo.py --input vmc      # VMC 형식 송신기(OSC over UDP 39539)와 무대의 VMC 입력
    python3 Tools/run_demo.py --input webcam   # 송신기 대신 웹캠 추적기(UDP 39700)와 무대의 웹캠 입력
    python3 Tools/run_demo.py --inputs bvh,vmc # 송신기 둘을 함께 띄우고 콘솔에서 Play 중에 바꾼다(첫 입력으로 시작)
    python3 Tools/run_demo.py --duration 30 --capture Logs/demo
    python3 Tools/run_demo.py --seed 7 --fault-dropout 0.05:0.5 --fault-occlusion left-arm:0.1:1.0

- 이 프로젝트 경로를 연 에디터가 있으면 그 에디터를 쓰고, 없으면 `unity open`으로 연다.
  다른 체크아웃(main이나 다른 워크트리)의 에디터는 건드리지 않는다. 모든 명령에 --project-path를 준다.
- 끝나는 때: Ctrl+C, SIGTERM, SIGHUP(터미널 창을 닫음), --duration이 지남, 에디터에서 Play를 끔,
  에디터나 송신기가 꺼짐. 셋 다 같은 정리 경로로 간다. 정리는 요청 파일과 송신기를 먼저 치우고, 터미널이
  닫혀 출력이 실패(OSError)해도 멈추지 않는다.
  끝나면 송신기를 멈추고, 아직 Play 중이면 Play를 끈다. --batchmode로 이 명령이 연 에디터는 닫는다.
  에디터가 열리는 중에 Ctrl+C를 눌러도 그 batchmode 에디터를 멈춘다. 창이 있는 에디터는 열어 둔다.
- 결함 옵션(--seed, --fault-dropout, --fault-occlusion, --fault-jitter)은 송신기에 그대로 넘긴다.
  결함을 넣으면 송신기가 결함 구간 로그를 Logs/demo-faults.jsonl에 쓴다(형식은 Tools/sender_faults.py).
- 송신기는 결함 제어 포트(--control-port, 기본 39601)를 열고 띄운다. 운영자 콘솔의 "결함" 칸이 이 포트로
  끊김·가림·떨림을 Play 중에 켜고 끈다(Tools/sender_control.py). 명령줄에서 주지 않은 결함은 꺼진 채
  시작하고, 켜고 끈 기록도 Logs/demo-faults.jsonl에 남는다. 0을 주면 제어 포트를 열지 않는다.
  띄우기 전에 쓸 결함 제어 포트가 비었는지 본다. 앞 데모의 송신기가 아직 쥐고 있으면 5초까지 기다리고,
  그래도 차 있으면 어느 포트를 어느 프로세스가 쥐었는지 찍고 아무것도 띄우지 않은 채 멈춘다(종료 코드 2, 이슈 #253).
- 아바타 파일이나 BVH 클립이 없으면 준비 명령을 알려 주고 아무것도 띄우지 않는다.
  Photon SDK는 데모에 필요 없다(Fusion 테스트만 SDK가 있을 때 컴파일된다).

- --input은 송신기와 무대의 입력을 함께 고른다(bvh: Tools/bvh_udp_sender.py와 UDP 39600, mvn:
  Tools/mvn_udp_sender.py와 UDP 9763, vmc: Tools/vmc_udp_sender.py와 UDP 39539, webcam: Tools/webcam_tracker.py와
  UDP 39700). Play 전에 고른 입력과 포트를 Logs/demo-input.json에 쓰고, 끝나면 지운다.
  장면의 입력 고르기(MotionInputSelector, 콘솔 어셈블리)가 그 파일을 읽어 Build 전에 무대에 입력을 넣는다.
  결함 제어 포트도 같은 파일에 실어, 콘솔의 결함 칸이 --control-port로 띄운 송신기에 묻는다.
  파일이 없으면(이 명령 없이 Play) 인스펙터 값(기본 bvh)을 쓴다.
- webcam은 송신기가 아니라 실제 입력이다. 추적기를 전용 가상 환경(Tools/webcam/.venv)의 python으로 띄우고
  (--camera로 카메라 번호, --webcam-video FILE이면 카메라 대신 그 영상을 되풀이해 읽는다), BVH 클립과 결함 옵션은 쓰지 않는다. 추적기에는 결함 제어 포트가 없어 요청 파일에
  controlPort 0을 쓰고, 콘솔의 결함 칸은 "이 입력에는 결함 제어가 없다"를 보인다. 가상 환경이나 모델이 없으면
  준비 명령을 알려 주고 아무것도 띄우지 않는다. 추적기가 카메라 없음, 권한 없음, 패키지 없음으로 멈추면 추적기가
  찍은 이유를 한 줄로 보이고 끝낸다(종료 코드 1).

- --inputs는 송신기(와 추적기) 여러 개를 한 번에 띄운다(쉼표로 나눈 이름, --input 대신). 입력마다 제 기본
  포트로 보내므로 겹치지 않는다. 결함 제어 포트는 첫 송신기가 --control-port(기본 39601)를, 다음 송신기가
  그다음 빈 번호(39602, …)를 연다. 요청 파일의 inputs에 띄운 입력 모두를 포트, 결함 제어 포트와 함께 적고,
  운영자 콘솔의 입력 칸이 그 사이를 Play 중에 바꾼다(이슈 #182). 띄우지 않은 입력으로 바꾸면 기다리는 중으로
  보인다. 첫 송신기 말고는 로그를 Logs/demo-sender-<입력>.log에, 결함 로그를 Logs/demo-faults-<입력>.jsonl에
  쓴다. 결함 옵션은 송신기마다 같이 넘기고 추적기에는 넘기지 않는다. --port는 입력이 하나일 때만 준다.

- --role-session은 역할 세션(이슈 #19 결정 4)으로 띄운다. 송신기와 에디터 Play는 위와 같고, 에디터가
  모션 오퍼레이터다(요청 파일 Logs/demo-role.json에 {"role": "operator", "session": 이름}). 무대가 준비되면
  맥용 빌드(Builds/macOS/VirtualLive.app)를 카메라 디렉터로 띄운다(--role director --session 이름,
  -avatarDirectory, 로그 Logs/demo-director.log). 둘은 Photon 클라우드의 같은 Shared 세션에 붙는다.
  디렉터는 1초마다 원격 지연과 지터 버퍼의 수를 Logs/net-director.csv에 쓴다(--net-log, 이슈 #189,
  표는 Tools/net_check_table.py).
  세션 이름은 --session으로 주거나, 주지 않으면 실행마다 새로 만든다(vl-날짜-시각-임의 4자리).
  빌드가 없으면 빌드 명령을 알려 주고 아무것도 띄우지 않는다. 디렉터 코드를 고쳤으면 다시 빌드한다.
  빌드에는 이 체크아웃의 Photon App ID가 들어가므로 빌드를 저장소나 외부에 올리지 않는다.
  --receive-impairment 프리셋(none, lan, wifi, bad)은 디렉터가 받은 포즈에 받는 쪽 흔들림 흉내
  (PacketImpairment)를 건다. 디렉터 앱에는 명령줄 --impairment로 넘기고 요청 파일에도 같은 키로 적는다.
  sudo 없이 비교할 때 쓴다. 실제 Photon 길의 흔들림은 Tools/net_impair.py(sudo)가 건다.
  끝나면 디렉터 앱을 멈추고 역할 요청 파일을 지운다(다음 보통 실행이 역할에 묶이지 않게). 디렉터 앱을
  닫아도 데모가 끝난다.

- --demo-script 파일은 시연 대본(Tools/demo_script.py, 이슈 #212)대로 녹화를 진행한다. --role-session과 함께 준다.
  대본에 나오는 입력을 --inputs처럼 함께 띄우고(첫 입력으로 시작), 디렉터가 컷을 쥐면(오퍼레이터 콘솔에
  "[RoleSession] the director holds the camera cuts") 결함을 모두 끄고 디렉터 컷을 첫 샷으로 맞춘 뒤
  --demo-lead초(기본 10) 세고 대본을 시작한다. 사람은 그 사이에 OBS 녹화를 시작한다. 대본의 시각에 맞춰 입력
  전환(콘솔 입력 버튼), 결함 켜고 끄기(송신기 결함 제어 포트), 클린업 단추(콘솔의 메우기·떨림 필터·발 고정·대기
  자세), 디렉터 컷(디렉터 앱에 숫자 키)을 넣고, 대본이 끝나면
  --demo-tail초(기본 5) 뒤에 데모를 끝낸다. 진행 기록은 Logs/demo-script.log에 남는다.
  웹캠 추적기가 준비되지 않았거나 --skip-webcam이면 추적기를 띄우지 않고 웹캠 입력 전환만 건너뛴다(알린다).
  --demo-script에는 --input, --inputs, --duration을 주지 않는다(대본이 정한다).

- --guide 파일은 단계 안내(이슈 #220)를 운영자 콘솔 맨 위에 띄운다. 예: --input webcam --guide
  Tools/demo_scripts/webcam-check.json. 안내 대본은 시연 대본과 같은 형식이고 장면 하나가 단계 하나다(제목이 지금 할
  동작). 동작은 0초의 입력 하나만 두고, 그 입력으로 띄운다(--input을 주면 같아야 한다).
  무대가 준비되면 `unity command script eval`로 콘솔의 안내 칸을 한 번 켠다. 시작 시각(벽시계)을 함께 넘겨 콘솔이 제
  시계로 지금 할 동작과 남은 시간, 다음 동작과 그때까지 남은 초를 매 프레임 센다. 안내는 콘솔(화면
  UI)에만 있고 Syphon 화면에는 없다. --demo-lead초(기본 10) 뒤 첫 단계가 시작하고, 대본 길이가 지나면 --demo-tail초
  (기본 5) 뒤 데모를 끝낸다(실행 시간은 대본이 정한다). 단계마다 시작 시각을 Logs/demo-guide.log에 밀리초까지 남긴다
  (에디터 콘솔에도 "[Guide] step"). --skip-webcam이면 추적기를 띄우지 않는다(무대의 webcam 입력은 기다리는 중).
  터미널에도 같은 안내를 찍는다(이슈 #222, GuideTimer): 단계 줄은 기록과 같은 줄(시각, 지금 동작, 다음 동작)이고
  그 사이에 남은 초를 보인다. TTY면 한 줄을 \r로 고쳐 쓰고, 아니면(에이전트 앱의 `!`, 파이프) 5초마다와 다음 단계
  3초 전부터 1초마다 한 줄씩 제어 문자 없이 찍고 바로 flush한다.
  --guide에는 --demo-script, --inputs, --duration을 주지 않는다.

무대는 MotionSource가 비어 있으면 BVH 소스를 직접 연다(StageBootstrap). 다른 입력은 무대 밖의 입력 고르기가
넣는다. 그래서 이 명령은 무대 코드를 바꾸지 않고 송신기, 요청 파일, 에디터만 다룬다.

- --external은 송신기를 띄우지 않는다(이슈 #161). 무대는 --input의 포트(vmc면 UDP 39539, --port로 바꾼다)에서
  외부 도구가 보내는 것을 받는다. 받는 주소는 어댑터의 기본인 루프백(127.0.0.1)이라 같은 맥의 도구는 127.0.0.1로
  보내면 된다(맥의 네트워크 주소로 보내면 받지 못한다). 송신기가 없으므로 결함 옵션, --control-port, --inputs,
  --demo-script와 함께 주지 않고, 요청 파일에 controlPort 0을 쓴다(콘솔의 결함 칸은 결함 제어가 없다고 보인다).
  BVH 클립도 보지 않는다. 웹캠은 원래 송신기가 아니라 받지 않는다.
- --vmc-out [HOST:]PORT는 무대가 준비된 뒤 `unity command script eval`로 무대 GameObject에 VmcMotionOutput을
  붙이고 켠다(이슈 #161). 장면 파일과 무대·입력 코드는 바꾸지 않는다(Play 중에만 붙고 Play를 끄면 사라진다).
  값 없이 주면 127.0.0.1:39540이다. 무대가 VMC를 받는 39539와 겹치지 않게 한 칸 옆이다. 받는 도구가 39539만
  받으면 --vmc-out 39539로 주고 무대 입력은 vmc가 아닌 것(bvh, webcam)으로 띄운다. 무대가 VMC로 받는 포트와 같은
  이 기기 주소로 보내게 하면 자기 출력을 다시 받으므로 시작 전에 거절한다. 켠 뒤 2초 지나 보낸 프레임 수와 보내기
  오류 수를 한 줄로 찍는다.
"""

import argparse
import json
import math
import os
import random
import shutil
import signal
import socket
import subprocess
import sys
import threading
import time
from pathlib import Path

import demo_script

ROOT = Path(__file__).resolve().parent.parent
SCENE = "Scenes/Stage"  # Assets/ 기준, unity command scene open의 --path 형식
DEFAULT_CLIP = ROOT / "MotionData" / "BandaiNamco" / "dataset-1_dance-short_normal_001.bvh"
SENDER = ROOT / "Tools" / "bvh_udp_sender.py"
INPUT_REQUEST = ROOT / "Logs" / "demo-input.json"  # MotionInputSelector.RequestFileName
ROLE_REQUEST = ROOT / "Logs" / "demo-role.json"  # RoleSessionRequest.FileName(역할 세션, 에디터)

# 역할 세션(이슈 #188): 디렉터로 띄우는 맥용 빌드. PlayerBuild.BuildMac이 만든다.
DIRECTOR_APP_REL = Path("Builds") / "macOS" / "VirtualLive.app"
DIRECTOR_EXE_REL = DIRECTOR_APP_REL / "Contents" / "MacOS" / "VirtualLive"
DIRECTOR_WINDOW_WIDTH = 2560  # 픽셀 단위, Retina에서 화면상 1280×720. 빌드는 창 크기 조절이 꺼져 있어 기본 화면상 320×212pt(픽셀 640×360)로 뜬다(이슈 #250)
DIRECTOR_WINDOW_HEIGHT = 1440
DIRECTOR_LOG_NAME = "demo-director.log"  # Logs/ 아래
NET_LOG_NAME = "net-director.csv"  # Logs/ 아래. 디렉터가 1초마다 원격 지연과 버퍼 수를 쓴다(이슈 #189)
NET_LOG_ARGUMENT = "--net-log"  # RoleSessionRequest.NetLogArgument
BUILD_MAC = ('/Applications/Unity/Hub/Editor/6000.7.0f1/Unity.app/Contents/MacOS/Unity -batchmode -nographics -quit '
             '-projectPath "$PWD" -buildTarget OSXUniversal -executeMethod VirtualLive.Editor.PlayerBuild.BuildMac '
             '-logFile Logs/build-mac.log  (에디터가 닫혀 있을 때. 열려 있으면 메뉴 VirtualLive/Build/Build macOS Player)')
# RoleSessionRequest와 같은 인자 이름과 세션 이름 규칙(출력 가능한 ASCII 1~64자, 공백 없음)
ROLE_ARGUMENT = "--role"
SESSION_ARGUMENT = "--session"
IMPAIRMENT_ARGUMENT = "--impairment"
MAX_SESSION_NAME = 64
# PacketImpairment.PresetNames, net_impair.PRESET_ORDER와 같다(테스트가 맞춰 본다)
IMPAIRMENT_PRESETS = ("none", "lan", "wifi", "bad")
AVATAR_DIRECTORY_ARGUMENT = "-avatarDirectory"  # StageLayout.AvatarDirectoryArgument


WEBCAM_REL = Path("Tools") / "webcam"  # 프로젝트 루트 기준
WEBCAM_DIR = ROOT / WEBCAM_REL
WEBCAM_VENV = WEBCAM_DIR / ".venv"  # 추적기 전용 가상 환경(gitignore). MediaPipe, OpenCV가 여기에만 있다
TRACKER = ROOT / "Tools" / "webcam_tracker.py"
MAKE_WEBCAM_VENV = ("python3 -m venv Tools/webcam/.venv && "
                    "Tools/webcam/.venv/bin/pip install -r Tools/webcam/requirements.txt")
FETCH_WEBCAM_MODELS = "python3 Tools/fetch_webcam_models.py"


def venv_python(venv, windows=None):
    """가상 환경의 python 경로. Windows는 Scripts/python.exe, 그 밖은 bin/python."""
    if windows is None:
        windows = os.name == "nt"
    if windows:
        return Path(venv) / "Scripts" / "python.exe"
    return Path(venv) / "bin" / "python"


class InputKind:
    def __init__(self, name, sender, port, tracker=False, python=None):
        self.name = name
        self.sender = sender
        self.port = port
        # True면 녹화를 흘리는 송신기가 아니라 실제 입력을 읽는 추적기다. 클립, 결함 옵션, 결함 제어 포트가 없다.
        self.tracker = tracker
        self.python = python  # 띄울 인터프리터. None이면 이 명령을 돌리는 python

    @property
    def fault_control(self):
        """송신기만 결함 제어 포트를 연다. 추적기는 실제 입력이라 없다(이슈 #20 결정 1)."""
        return not self.tracker

    @property
    def label(self):
        return "추적기" if self.tracker else "송신기"


# 고를 수 있는 입력: 송신기와 기본 포트. 이름과 포트는 MotionInputSelector.Inputs와 같다(테스트가 맞춰 본다).
INPUTS = {
    "bvh": InputKind("bvh", SENDER, 39600),  # BvhUdpMotionSource.DefaultPort
    "mvn": InputKind("mvn", ROOT / "Tools" / "mvn_udp_sender.py", 9763),  # MvnUdpMotionSource.DefaultPort
    "vmc": InputKind("vmc", ROOT / "Tools" / "vmc_udp_sender.py", 39539),  # VmcUdpMotionSource.DefaultPort
    # WebcamUdpMotionSource.DefaultPort, webcam_stream.DEFAULT_PORT
    "webcam": InputKind("webcam", TRACKER, 39700, tracker=True, python=venv_python(WEBCAM_VENV)),
}
DEFAULT_INPUT = "bvh"
FAULT_LOG = ROOT / "Logs" / "demo-faults.jsonl"
DEFAULT_CONTROL_PORT = 39601  # sender_control.DEFAULT_PORT, FaultSection.DefaultControlPort와 같다

# StageLayout.Avatars의 파일 이름. 바뀌면 여기도 고친다(테스트가 두 곳을 맞춰 본다).
AVATAR_DIR = Path("Assets") / "Avatars" / "Downloaded"
AVATAR_FILES = ("AvatarSample_A.vrm", "AvatarSample_C.vrm")

FETCH_AVATARS = "python3 Tools/fetch_avatars.py"

STAGE_READY = "[Stage] ready"
STAGE_FAILURES = ("[Stage] avatar files missing", "[Stage] failed")

DEMO_SCRIPT_LOG = ROOT / "Logs" / "demo-script.log"
DEMO_GUIDE_LOG = ROOT / "Logs" / "demo-guide.log"
DIRECTOR_TIMEOUT = 120.0  # 초. 디렉터 앱이 Photon 세션에 붙어 컷을 쥘 때까지 기다리는 시간

READY_TIMEOUT = 180.0  # 초. 첫 Play는 아바타 두 명을 불러오느라 수십 초 걸릴 수 있다
POLL_INTERVAL = 1.0
PORT_WAIT = 5.0  # 초. 앞 데모의 송신기가 결함 제어 포트를 놓기까지 기다린다(이슈 #253)


def say(*args, **kwargs):
    """print. 터미널이 닫혀(SIGHUP 뒤) 출력이 OSError(EIO 등)를 내면 버린다. 정리를 막지 않으려는 것이다."""
    try:
        print(*args, **kwargs)
    except OSError:
        pass


def quiet(out):
    """출력 함수가 OSError를 내도 그 줄만 버리고 넘어가게 감싼다."""
    def call(*args, **kwargs):
        try:
            out(*args, **kwargs)
        except OSError:
            pass
    return call


class DemoError(Exception):
    """사용자에게 보여 주고 멈출 오류. 메시지에 다음에 할 일을 쓴다."""


WEBCAM_MODELS = ("face_landmarker.task", "pose_landmarker_full.task")  # fetch_webcam_models의 FACE, POSE


def missing_prerequisites(root, clip, input_kind=None, with_tracker=True, with_sender=True):
    """없는 준비물과 그것을 준비하는 명령을 (무엇, 명령) 목록으로 돌려준다.

    추적기 입력은 BVH 클립 대신 추적기 가상 환경의 python과 모델을 본다(root 기준). with_tracker가 False면
    (--skip-webcam, 추적기를 띄우지 않음) 추적기 입력에는 아바타만 본다. with_sender가 False면(--external,
    송신기를 띄우지 않음) 아바타만 본다.
    """
    root = Path(root)
    missing = []
    avatars = [name for name in AVATAR_FILES if not (root / AVATAR_DIR / name).is_file()]
    if avatars:
        missing.append((f"아바타 파일 ({', '.join(avatars)})", FETCH_AVATARS))
    if not with_sender:
        return missing
    if input_kind is not None and input_kind.tracker and not with_tracker:
        return missing
    if input_kind is not None and input_kind.tracker:
        venv = root / WEBCAM_REL / ".venv"
        if not venv_python(venv).is_file():
            missing.append((f"웹캠 추적기 가상 환경 ({venv_python(venv)} 없음)", MAKE_WEBCAM_VENV))
        models = root / WEBCAM_REL / "models"
        absent = [name for name in WEBCAM_MODELS if not (models / name).is_file()]
        if absent:
            missing.append((f"웹캠 모델 ({', '.join(absent)})", FETCH_WEBCAM_MODELS))
        return missing
    if not Path(clip).is_file():
        missing.append((f"BVH 클립 ({clip})", "python3 Tools/fetch_bandai_clips.py"))
    return missing


def find_unity_cli():
    found = shutil.which("unity")
    if found:
        return found
    home = Path.home() / ".unity" / "bin" / "unity"
    return str(home) if home.is_file() else None


def same_path(a, b):
    try:
        return Path(a).resolve() == Path(b).resolve()
    except OSError:
        return False


def editor_for_project(status, project):
    """`unity status --json`의 data에서 이 프로젝트 경로를 연 에디터를 찾는다. 없으면 None."""
    for item in (status or {}).get("instances", []):
        path = item.get("projectPath") or item.get("project")
        if path and same_path(path, project):
            return item
    return None


def find_line(entries, needles):
    for entry in entries:
        message = entry.get("message", "")
        for needle in needles:
            if needle in message:
                return message
    return None


class UnityCli:
    """Unity CLI를 이 프로젝트에만 묶어 부른다. run은 테스트에서 바꿔 낄 수 있다."""

    def __init__(self, exe, project, run=subprocess.run, popen=subprocess.Popen, killpg=os.killpg):
        self.exe = exe
        self.project = str(project)
        self._run = run
        self._popen = popen
        self._killpg = killpg

    def _call(self, args, timeout=60):
        proc = self._run(
            [self.exe, "--no-banner", "--non-interactive", *args],
            capture_output=True,
            text=True,
            timeout=timeout,
        )
        return proc.returncode, proc.stdout, proc.stderr

    def status(self):
        code, out, err = self._call(["status", "--json"])
        try:
            result = json.loads(out)
        except json.JSONDecodeError:
            result = {}
        if code != 0:
            # 열린 에디터가 하나도 없으면 실패 코드와 함께 빈 목록을 준다.
            codes = {e.get("code") for e in result.get("errors", [])}
            if "STATUS_NO_INSTANCES" in codes:
                return {"instances": []}
            raise DemoError(f"`unity status` 실패: {(err or out).strip()}")
        return result.get("data", {})

    def open(self, batchmode, timeout):
        args = ["open", self.project, "--until-ready", "--timeout", str(int(timeout))]
        if batchmode:
            args.append("--batchmode")
        # `unity open`이 띄운 에디터는 그 자식이고 같은 프로세스 그룹에 든다. 새 세션으로 띄워 터미널의
        # Ctrl+C가 이 명령에만 오게 하고, 열리는 중에 멈추면 batchmode 에디터까지 그룹째 멈춘다.
        proc = self._popen(
            [self.exe, "--no-banner", "--non-interactive", *args],
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            start_new_session=True,
        )
        try:
            out, err = proc.communicate(timeout=timeout + 30)
        except BaseException as e:  # Ctrl+C, SIGTERM, 시간 초과
            self._stop_opening(proc, batchmode)
            for pipe in (proc.stdout, proc.stderr):
                if pipe is not None:
                    pipe.close()
            if isinstance(e, subprocess.TimeoutExpired):
                raise DemoError(f"에디터가 {timeout + 30:.0f}초 안에 열리지 않았다.") from None
            raise
        code = proc.returncode
        if code != 0:
            text = (err or out).strip()
            hint = ""
            if "Software Terms" in text:
                hint = ("\n처음 한 번은 에디터 창에서 Unity Editor Software Terms에 동의해야 한다. "
                        "동의한 뒤 다시 실행하거나, 창 없이 돌리려면 --batchmode를 붙인다.")
            raise DemoError(f"에디터를 열지 못했다: {text}{hint}")

    def command(self, *args, timeout=60):
        """`unity command ... --result-only`. 성공하면 결과(JSON)를, 실패하면 DemoError를 낸다."""
        code, out, err = self._call(
            ["command", *args, "--project-path", self.project, "--result-only"], timeout=timeout
        )
        try:
            result = json.loads(out) if out.strip() else None
        except json.JSONDecodeError:
            result = None
        if code != 0 or (isinstance(result, dict) and result.get("success") is False):
            errors = result.get("errors") if isinstance(result, dict) else None
            message = "; ".join(e.get("message", "") for e in errors or []) or (err or out).strip()
            raise DemoError(f"`unity command {' '.join(args)}` 실패: {message}")
        return result

    def _stop_opening(self, proc, batchmode, grace=30.0):
        """열던 `unity open`을 멈춘다. batchmode면 그 프로세스 그룹(CLI와 에디터)을 SIGTERM으로, 그래도 남으면
        SIGKILL로 멈춘다. 창이 있는 에디터는 사용자가 쓰려던 것이라 남기고 CLI만 멈춘다."""
        if not batchmode:
            if proc.poll() is None:
                proc.terminate()
                proc.wait()
            return
        if not self._stop_group(proc, signal.SIGTERM, grace):
            self._stop_group(proc, signal.SIGKILL, 5.0)
        try:
            proc.wait(timeout=5)  # 끝난 CLI를 거둔다
        except subprocess.TimeoutExpired:
            pass
        say("열던 batchmode 에디터를 멈췄다.")

    def _stop_group(self, proc, sig, timeout):
        """그룹에 sig를 보내고 그룹이 빌 때까지 기다린다. 비면 True."""
        try:
            self._killpg(proc.pid, sig)
        except ProcessLookupError:
            return True
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            proc.poll()  # CLI를 거둬야 그룹에 좀비가 남지 않는다
            try:
                self._killpg(proc.pid, 0)
            except (ProcessLookupError, PermissionError):
                # macOS는 그룹에 좀비만 남으면 EPERM을 준다. 어느 쪽이든 살아 있는 프로세스가 없다.
                return True
            time.sleep(0.2)
        return False

    def close(self, timeout=30):
        self._call(["close", self.project, "--timeout", str(int(timeout))], timeout=timeout + 15)

    # 자주 쓰는 명령
    def editor_status(self):
        return self.command("editor", "status") or {}

    def console_cursor(self):
        result = self.command("console", "get", "--tail", "1") or {}
        return result.get("cursor", -1), result.get("session")

    def console_since(self, cursor, session):
        args = ["console", "get", "--tail", "200", "--since", str(cursor)]
        if session:
            args += ["--since-session", session]
        result = self.command(*args) or {}
        return result.get("entries", []), result.get("cursor", cursor), result.get("session", session)


class Feed:
    """함께 띄우는 입력 하나(--inputs의 첫 입력 말고): 종류, 포트, 결함 제어 포트(0이면 없음)와 그 프로세스."""

    def __init__(self, kind, port, control_port=0):
        self.kind = kind
        self.port = port
        self.control_port = 0 if kind.tracker else control_port
        self.process = None
        self.log = None
        self.log_path = None


def assign_control_ports(kinds, base):
    """송신기마다 겹치지 않는 결함 제어 포트를 준다. 첫 송신기가 base, 다음은 그다음 빈 번호.

    입력 포트와도 겹치지 않는다. 추적기와 base 0(열지 않음)은 0이다. kinds 순서의 목록을 돌려준다.
    """
    used = {kind.port for kind in kinds}
    ports = []
    next_port = base
    for kind in kinds:
        if kind.tracker or not base:
            ports.append(0)
            continue
        while next_port in used:
            next_port += 1
        ports.append(next_port)
        used.add(next_port)
        next_port += 1
    return ports


def port_free(port, host="127.0.0.1"):
    """송신기의 결함 제어 서버(sender_control.ControlServer)처럼 UDP host:port에 bind해 본다. 되면 True."""
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        sock.bind((host, port))
    except OSError:
        return False
    finally:
        sock.close()
    return True


def wait_ports_free(ports, timeout=PORT_WAIT, interval=0.25, free=port_free, clock=time.monotonic,
                    sleep=time.sleep, waiting=None):
    """ports가 모두 빌 때까지 timeout초 기다린다. 그래도 찬 포트의 목록을 돌려준다(모두 비면 빈 목록).

    앞 데모를 Ctrl+C로 멈춘 직후에는 그 송신기가 아직 포트를 쥐고 있을 수 있다(이슈 #253)."""
    deadline = clock() + timeout
    told = False
    while True:
        busy = [port for port in ports if not free(port)]
        if not busy or clock() >= deadline:
            return busy
        if waiting is not None and not told:
            waiting(busy)  # 처음 찼을 때 한 번 알린다
            told = True
        sleep(interval)


def port_holder(port, run=subprocess.run):
    """UDP port를 쥔 프로세스를 lsof로 찾아 "이름(pid N)"으로 돌려준다. 모르면 None."""
    try:
        result = run(["lsof", "-nP", f"-iUDP:{port}", "-Fpc"], capture_output=True, text=True, timeout=5)
    except (OSError, subprocess.SubprocessError):
        return None
    holders = []
    pid = None
    for line in result.stdout.splitlines():
        if line.startswith("p"):
            pid = line[1:]
        elif line.startswith("c") and pid is not None:
            holders.append(f"{line[1:]}(pid {pid})")
            pid = None
    return ", ".join(holders) or None


def busy_ports_message(busy, timeout=PORT_WAIT, holder=None):
    holder = holder or port_holder
    lines = [f"송신기의 결함 제어 포트가 {timeout:g}초를 기다려도 비지 않아 아무것도 띄우지 않고 멈춘다."]
    for port in busy:
        who = holder(port)
        lines.append(f"  - UDP {port}: {who or '쥔 프로세스를 찾지 못했다'}")
    lines.append("앞 데모의 송신기가 남았으면 그 프로세스를 끝내거나 잠시 뒤 다시 실행한다. "
                 "다른 도구가 쓰는 포트면 --control-port로 다른 번호를 준다.")
    return "\n".join(lines)


def parse_inputs(text):
    """--inputs의 'bvh,vmc'를 InputKind 목록으로. 모르는 이름, 겹치는 이름, 빈 목록이면 DemoError."""
    names = [name.strip().lower() for name in text.split(",") if name.strip()]
    if not names:
        raise DemoError("--inputs에 입력이 없다. 예: --inputs bvh,vmc")
    unknown = [name for name in names if name not in INPUTS]
    if unknown:
        raise DemoError(f"모르는 입력: {', '.join(unknown)}. 고를 수 있는 입력: {', '.join(sorted(INPUTS))}")
    if len(set(names)) != len(names):
        raise DemoError(f"--inputs에 같은 입력이 두 번 있다: {text}")
    return [INPUTS[name] for name in names]


def valid_session_name(name):
    """RoleSessionRequest.IsValidSessionName과 같다: 출력 가능한 ASCII(0x21~0x7E) 1~64자."""
    return bool(name) and len(name) <= MAX_SESSION_NAME and all(0x21 <= ord(c) <= 0x7E for c in name)


def new_session_name(now=None, rng=None):
    """실행마다 새 세션 이름: vl-YYYYMMDD-HHMMSS-xxxx(임의 16진 4자리). 같은 초에 둘을 띄워도 겹치지 않게."""
    now = time.localtime() if now is None else now
    rng = rng or random.SystemRandom()
    return f"vl-{time.strftime('%Y%m%d-%H%M%S', now)}-{rng.randrange(0x10000):04x}"


def director_command(root, session, impairment=None):
    """디렉터 앱을 띄우는 명령. 창 모드(픽셀 2560×1440, Retina에서 화면상 1280×720)로 띄우고 아바타 폴더와 역할, 세션, 흉내 프리셋, 원격 수치 로그, 로그 파일을 준다."""
    root = Path(root)
    cmd = [str(root / DIRECTOR_EXE_REL),
           AVATAR_DIRECTORY_ARGUMENT, str(root / AVATAR_DIR),
           ROLE_ARGUMENT, "director", SESSION_ARGUMENT, session]
    if impairment:
        cmd += [IMPAIRMENT_ARGUMENT, impairment]
    cmd += [NET_LOG_ARGUMENT, str(root / "Logs" / NET_LOG_NAME)]
    cmd += ["-screen-fullscreen", "0",
            "-screen-width", str(DIRECTOR_WINDOW_WIDTH), "-screen-height", str(DIRECTOR_WINDOW_HEIGHT),
            "-logFile", str(root / "Logs" / DIRECTOR_LOG_NAME)]
    return cmd


def missing_director_build(root):
    """디렉터 빌드가 없으면 (무엇, 명령), 있으면 None."""
    exe = Path(root) / DIRECTOR_EXE_REL
    if exe.is_file():
        return None
    return (f"디렉터로 띄울 맥용 빌드 ({DIRECTOR_APP_REL} 없음)", BUILD_MAC)


class SenderStopped(Exception):
    """무대를 기다리는 중에 송신기나 추적기가 끝났다. 이유는 Demo.stop_reason에 있다."""


def last_line(path):
    """로그 파일의 마지막 빈 줄 아닌 줄. 없거나 못 읽으면 None."""
    try:
        lines = Path(path).read_text(encoding="utf-8", errors="replace").splitlines()
    except OSError:
        return None
    for line in reversed(lines):
        if line.strip():
            return line.strip()
    return None


class GuideTimer:
    """--guide 때 터미널에 지금 단계의 남은 초를 보여 준다(이슈 #222). 시각은 Runner와 같은 0초(start, clock 기준)다.

    TTY면 한 줄을 \\r로 제자리에서 고쳐 쓴다(3초 안이면 노란색). TTY가 아니면(에이전트 앱의 `!`, 파이프) 제어 문자
    없이 줄로 찍는다: 남은 초가 5의 배수일 때와 다음 단계 3초 전부터 1초마다. 단계에 들어선 첫 초는 찍지 않는다
    (단계 시작 줄이 대신한다). 찍을 때마다 바로 flush한다. 다른 줄은 line()으로 찍어 타이머 줄과 섞이지 않게 한다.
    """

    SOON = 3  # 초. 이만큼 남으면 1초마다 찍고, TTY면 색을 바꾼다
    EVERY = 5  # 초. 그 밖에는 남은 초가 이 배수일 때만 찍는다(TTY 아닐 때)
    YELLOW, RESET, CLEAR = "\x1b[33m", "\x1b[0m", "\x1b[K"

    def __init__(self, script, start, stream, clock=time.monotonic, tty=None):
        self.script = script
        self.start = start
        self.stream = stream
        self.clock = clock
        if tty is None:
            try:
                tty = stream.isatty()
            except (AttributeError, ValueError):
                tty = False
        self.tty = bool(tty)
        self.lock = threading.Lock()
        self.shown = None  # 마지막으로 보인 (단계, 남은 초)
        self.drawn = False  # TTY에 고쳐 쓰는 줄이 떠 있다
        self._stop = threading.Event()
        self._thread = None

    def phase(self, now):
        """(단계 번호 또는 -1(시작 전), 남은 초(올림), 그 구간의 길이, 다음 동작). 대본이 끝났으면 None."""
        t = now - self.start
        scenes = self.script.scenes
        if t < 0:
            return -1, math.ceil(-t), None, scenes[0].title
        for scene in scenes:
            if scene.at <= t < scene.end:
                following = scenes[scene.index + 1].title if scene.index + 1 < len(scenes) else None
                return scene.index, math.ceil(scene.end - t), scene.end - scene.at, following
        return None

    @staticmethod
    def text(index, left, following):
        if index < 0:
            return f"  시작까지 {left}초 · 첫 단계: {following}"
        upcoming = f"다음: {following}" if following else "다음: 끝"
        return f"  단계 {index + 1} · 남은 {left}초 · {upcoming}"

    def _write(self, text):
        try:
            self.stream.write(text)
            self.stream.flush()
        except (OSError, ValueError):
            pass

    def tick(self):
        with self.lock:
            phase = self.phase(self.clock())
            if phase is None:
                self._erase()
                return
            index, left, length, following = phase
            if (index, left) == self.shown:
                return
            first = self.shown is None or self.shown[0] != index
            self.shown = (index, left)
            text = self.text(index, left, following)
            if self.tty:
                color = left <= self.SOON
                self._write("\r" + (self.YELLOW if color else "") + text + (self.RESET if color else "") + self.CLEAR)
                self.drawn = True
            elif not first and (left % self.EVERY == 0 or left <= self.SOON) and (
                    length is None or left < length):
                self._write(text + "\n")

    def _erase(self):
        if self.drawn:
            self._write("\r" + self.CLEAR)
            self.drawn = False

    def line(self, text):
        """다른 줄 하나. TTY면 고쳐 쓰던 줄을 지우고 찍은 뒤 다음 tick에 다시 그린다."""
        with self.lock:
            self._erase()
            if self.tty:
                self.shown = None if self.shown is None else (self.shown[0], None)
            self._write(text + "\n")

    def run_in_background(self, interval=0.05):
        def loop():
            while not self._stop.wait(interval):
                self.tick()
        self._thread = threading.Thread(target=loop, name="guide-timer", daemon=True)
        self._thread.start()

    def close(self):
        self._stop.set()
        if self._thread is not None:
            self._thread.join(timeout=1)
        with self.lock:
            self._erase()


class Demo:
    def __init__(self, cli, root, clip, port, batchmode, out=say, clock=time.monotonic,
                 sleep=time.sleep, popen=subprocess.Popen, fault_args=(), control_port=0,
                 input_kind=None, request_path=INPUT_REQUEST, camera=0, extra_inputs=(),
                 role_session=None, role_request_path=ROLE_REQUEST, impairment=None, skip_tracker=False,
                 external=False, vmc_out=None, webcam_video=None):
        self.cli = cli
        self.input = input_kind or INPUTS[DEFAULT_INPUT]
        self.request_path = Path(request_path)
        self.root = Path(root)
        self.clip = Path(clip)
        self.port = port
        self.batchmode = batchmode
        self.out = quiet(out)
        self.clock = clock
        self.sleep = sleep
        self.popen = popen
        self.fault_args = list(fault_args)  # 송신기에 그대로 넘기는 결함 옵션
        self.control_port = control_port  # 0이면 송신기의 결함 제어 포트를 열지 않는다
        self.camera = camera  # 추적기의 카메라 번호
        self.webcam_video = webcam_video  # 주면 추적기가 카메라 대신 이 영상을 되풀이해 읽는다
        self.extra = list(extra_inputs)  # 함께 띄우는 다른 입력(Feed). 콘솔에서 Play 중에 바꾼다
        self.role_session = role_session  # 역할 세션 이름. None이면 역할 세션 없이 지금처럼 돈다
        self.role_request_path = Path(role_request_path)
        self.impairment = impairment  # 디렉터가 받은 포즈에 거는 받는 쪽 흉내 프리셋. None이면 없음
        self.skip_tracker = skip_tracker  # True면 첫 입력이 추적기여도 띄우지 않는다(--guide --skip-webcam)
        self.external = external  # True면 송신기를 띄우지 않고 외부 도구가 보내는 것을 받는다(--external)
        self.vmc_out = vmc_out  # (주소, 포트). 무대가 준비되면 VMC 출력을 붙여 켠다(--vmc-out). None이면 없음
        self.director = None  # 디렉터 앱 프로세스
        self.sender = None
        self.sender_log = None
        self.sender_log_path = None
        self.sender_failed = False  # 송신기나 추적기가 0이 아닌 코드로 스스로 끝났다
        self.opened_editor = False
        self.started_play = False
        self.stop_reason = None

    # 시작
    def ensure_editor(self, open_timeout):
        editor = editor_for_project(self.cli.status(), self.root)
        if editor:
            self.out(f"에디터 사용: pid {editor.get('pid')}, 상태 {editor.get('state')}"
                     f"{' (batchmode)' if editor.get('batchmode') else ''}")
            return
        mode = "batchmode" if self.batchmode else "창"
        self.out(f"이 프로젝트를 연 에디터가 없다. 에디터를 연다({mode}). 처음이면 몇 분 걸린다…")
        self.cli.open(self.batchmode, open_timeout)
        self.opened_editor = True
        if not editor_for_project(self.cli.status(), self.root):
            raise DemoError("에디터를 열었지만 `unity status`에 이 프로젝트가 보이지 않는다.")

    def start_sender(self, log_path):
        log_path = Path(log_path)
        if self.external:
            self.out(f"송신기를 띄우지 않는다(--external). 무대의 {self.input.name} 입력은 127.0.0.1:{self.port}에서 "
                     "외부 도구를 기다린다.")
        elif self.skip_tracker and self.input.tracker:
            self.out(f"{self.input.label}를 띄우지 않는다({self.input.name}, --skip-webcam). "
                     f"무대의 {self.input.name} 입력은 UDP {self.port}에서 기다리는 중으로 남는다.")
        else:
            self.sender, self.sender_log = self._launch(self.input, self.port, self.control_port, log_path, FAULT_LOG)
            self.sender_log_path = log_path
        for feed in self.extra:
            # 함께 띄우는 입력은 로그와 결함 로그를 따로 쓴다(송신기가 결함 로그를 새로 쓰므로 나눈다)
            feed.log_path = log_path.with_name(f"{log_path.stem}-{feed.kind.name}{log_path.suffix}")
            fault_log = FAULT_LOG.with_name(f"{FAULT_LOG.stem}-{feed.kind.name}{FAULT_LOG.suffix}")
            feed.process, feed.log = self._launch(feed.kind, feed.port, feed.control_port, feed.log_path, fault_log)

    def _launch(self, kind, port, control_port, log_path, fault_log):
        """송신기나 추적기 하나를 띄운다. (프로세스, 로그 파일)을 돌려준다."""
        log_path.parent.mkdir(parents=True, exist_ok=True)
        log = open(log_path, "w", encoding="utf-8")
        python = str(kind.python or sys.executable)
        if kind.tracker:
            # 추적기는 실제 입력이다. 클립, 결함 옵션, 결함 제어 포트를 넘기지 않는다.
            if self.webcam_video is not None:
                cmd = [python, "-u", str(kind.sender), "--port", str(port), "--video", str(self.webcam_video), "--loop"]
                what = f"영상 {Path(self.webcam_video).name}(되풀이)"
            else:
                cmd = [python, "-u", str(kind.sender), "--port", str(port), "--camera", str(self.camera)]
                what = f"카메라 {self.camera}번"
        else:
            cmd = [python, "-u", str(kind.sender), "--clip", str(self.clip), "--port", str(port)]
            if control_port:
                cmd += ["--control-port", str(control_port)]
            if self.fault_args or control_port:
                cmd += self.fault_args + ["--fault-log", str(fault_log)]
            what = self.clip.name
        # 새 프로세스 그룹: 터미널의 Ctrl+C는 이 명령이 받고, 송신기는 정리할 때 따로 멈춘다.
        process = self.popen(cmd, cwd=str(self.root), stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
        self.out(f"{kind.label} 시작({kind.name}): pid {process.pid}, {what} → 127.0.0.1:{port} "
                 f"(로그 {log_path})")
        if not kind.fault_control:
            self.out("결함 제어: 없음 (추적기는 실제 입력이다)")
        elif control_port:
            self.out(f"결함 제어: 127.0.0.1:{control_port} (운영자 콘솔의 결함 칸)")
        return process, log

    def write_input_request(self):
        """무대의 입력 고르기가 Play 때 읽을 요청 파일을 쓴다. cleanup이 지운다."""
        self.request_path.parent.mkdir(parents=True, exist_ok=True)
        request = {"input": self.input.name, "port": self.port}
        if not self.input.fault_control or self.external:
            request["controlPort"] = 0  # 이 입력에는 결함 제어가 없다. 콘솔의 결함 칸이 그렇다고 보인다
        elif self.control_port:
            request["controlPort"] = self.control_port  # 콘솔의 결함 칸이 이 포트에 묻는다
        if self.extra:
            # 띄운 입력 모두. 콘솔의 입력 칸이 이 사이를 Play 중에 바꾸고, 결함 칸이 그 입력의 제어 포트에 묻는다
            launched = [dict(request)]
            for feed in self.extra:
                entry = {"input": feed.kind.name, "port": feed.port}
                if not feed.kind.fault_control:
                    entry["controlPort"] = 0
                elif feed.control_port:
                    entry["controlPort"] = feed.control_port
                launched.append(entry)
            request["inputs"] = launched
        self.request_path.write_text(json.dumps(request) + "\n", encoding="utf-8")
        self.out(f"무대 입력: {self.input.name}, UDP {self.port} ({self.request_path})")
        for feed in self.extra:
            self.out(f"콘솔에서 바꿀 수 있는 입력: {feed.kind.name}, UDP {feed.port}")

    def start_vmc_output(self, settle=2.0):
        """무대 GameObject에 VMC 출력을 붙여 켠다(--vmc-out). 무대가 준비된 뒤 부른다. 못 켜면 DemoError."""
        host, port = self.vmc_out
        answer = demo_script.eval_text(self.cli.command("script", "eval", "--code", vmc_output_code(host, port),
                                                        timeout=30))
        if answer != VMC_OUTPUT_STARTED:
            raise DemoError(f"VMC 출력을 켜지 못했다({answer or '답 없음'}).")
        self.out(f"VMC 출력: 무대가 입힌 자세를 {host}:{port}로 보낸다(VmcMotionOutput, Play를 끄면 사라진다).")
        if settle > 0:
            self.sleep(settle)
        try:
            status = demo_script.eval_text(self.cli.command("script", "eval", "--code", VMC_OUTPUT_STATUS_CODE,
                                                            timeout=30))
        except DemoError as e:
            status = str(e)
        self.out(f"VMC 출력 상태: {status}")
        return status

    def remove_input_request(self):
        try:
            self.request_path.unlink()
        except FileNotFoundError:
            pass

    # 역할 세션
    def write_role_request(self):
        """에디터(오퍼레이터)가 Play 때 읽을 역할 요청 파일. 역할 세션이 아니면 옛 파일을 지운다.

        지난 실행이 남긴 파일이 있으면 보통 실행도 역할에 묶이므로, 역할 세션이 아닐 때도 지운다.
        """
        if not self.role_session:
            self.remove_role_request()
            return
        self.role_request_path.parent.mkdir(parents=True, exist_ok=True)
        request = {"role": "operator", "session": self.role_session}
        if self.impairment:
            request["impairment"] = self.impairment  # 오퍼레이터는 쓰지 않는다. 디렉터와 같은 요청을 남긴다
        self.role_request_path.write_text(json.dumps(request) + "\n", encoding="utf-8")
        self.out(f"역할 세션: {self.role_session} (에디터 = 오퍼레이터, {self.role_request_path})")

    def remove_role_request(self):
        try:
            self.role_request_path.unlink()
        except FileNotFoundError:
            pass

    def start_director(self):
        """맥용 빌드를 디렉터로 띄운다. 무대가 준비된 뒤 부른다."""
        cmd = director_command(self.root, self.role_session, self.impairment)
        Path(cmd[-1]).parent.mkdir(parents=True, exist_ok=True)
        # 새 프로세스 그룹: 터미널의 Ctrl+C는 이 명령이 받고, 디렉터는 정리할 때 따로 멈춘다.
        self.director = self.popen(cmd, cwd=str(self.root), stdout=subprocess.DEVNULL,
                                   stderr=subprocess.DEVNULL, start_new_session=True)
        what = f", 받는 쪽 흉내 {self.impairment}" if self.impairment else ""
        net_log = cmd[cmd.index(NET_LOG_ARGUMENT) + 1]
        self.out(f"디렉터 앱 시작: pid {self.director.pid}, 세션 {self.role_session}{what} (로그 {cmd[-1]}, 원격 수치 {net_log})")

    def stop_director(self, grace=10):
        if self.director is None:
            return
        if self.director.poll() is None:
            self.director.terminate()  # 플레이어는 SIGTERM에 Application.Quit처럼 끝난다
            try:
                self.director.wait(timeout=grace)
            except subprocess.TimeoutExpired:
                self.director.kill()
                self.director.wait()
        self.out(f"디렉터 앱 멈춤: 종료 코드 {self.director.returncode}")
        self.director = None

    def enter_play(self):
        status = self.cli.editor_status()
        if status.get("compiling"):
            self.out("에디터가 컴파일 중이다. 끝나기를 기다린다…")
            self.wait_until(lambda: not self.cli.editor_status().get("compiling"), 300, "컴파일")
        if status.get("playMode") == "playing" or status.get("status") == "playing":
            self.out("에디터가 이미 Play 중이다. 끄고 데모 장면으로 다시 들어간다.")
            self.cli.command("editor.playmode", "stop")
            self.wait_until(lambda: self.cli.editor_status().get("playMode") != "playing", 60, "Play 끄기")
        try:
            self.cli.command("scene", "open", "--path", SCENE)
        except DemoError as e:
            raise DemoError(f"{e}\n열린 장면에 저장하지 않은 변경이 있으면 저장하거나 되돌린 뒤 다시 실행한다.")
        cursor, session = self.cli.console_cursor()
        self.cli.command("editor.playmode", "start")
        self.started_play = True
        self.out(f"{SCENE}.unity를 열고 Play 모드로 들어갔다. 무대를 기다린다…")
        return cursor, session

    def wait_stage_ready(self, cursor, session, timeout=READY_TIMEOUT):
        deadline = self.clock() + timeout
        while self.clock() < deadline:
            entries, cursor, session = self.cli.console_since(cursor, session)
            failure = find_line(entries, STAGE_FAILURES)
            if failure:
                raise DemoError(f"무대를 만들지 못했다: {failure}")
            ready = find_line(entries, (STAGE_READY,))
            if ready:
                self.out(ready)
                return ready
            if self.check_running():
                raise SenderStopped()
            self.sleep(POLL_INTERVAL)
        raise DemoError(f"{timeout:.0f}초 안에 '{STAGE_READY}' 로그가 오지 않았다. 에디터 콘솔을 본다.")

    def capture(self, directory, count=3, interval=2.0):
        directory = Path(directory)
        directory.mkdir(parents=True, exist_ok=True)
        paths = []
        for i in range(count):
            if i:
                self.sleep(interval)
            path = (directory / f"frame-{i + 1}.png").resolve()
            self.cli.command("capture", "game_view", "--source", "camera", "--output-path", str(path))
            paths.append(path)
            self.out(f"화면 저장: {path}")
        return paths

    # 도는 동안
    def check_running(self):
        """끝낼 이유가 생기면 stop_reason을 채우고 True. 함께 띄운 입력이 끝나도 끝낸다."""
        processes = [(self.sender, self.input, self.sender_log, self.sender_log_path)]
        processes += [(feed.process, feed.kind, feed.log, feed.log_path) for feed in self.extra]
        for process, kind, log, log_path in processes:
            if process is None or process.poll() is None:
                continue
            code = process.returncode
            reason = f"{kind.label}가 끝났다({kind.name}, 종료 코드 {code})" if self.extra \
                else f"{kind.label}가 끝났다(종료 코드 {code})"
            if code != 0:
                # 추적기는 카메라 없음, 권한 없음, 패키지 없음을 한 줄로 찍고 끝난다. 그 줄을 붙인다.
                self.sender_failed = True
                if log is not None:
                    log.flush()
                line = last_line(log_path) if log_path else None
                if line:
                    reason += f": {line}"
            self.stop_reason = reason
            return True
        if self.director is not None and self.director.poll() is not None:
            self.stop_reason = f"디렉터 앱이 끝났다(종료 코드 {self.director.returncode})"
            return True
        return False

    def wait_until(self, predicate, timeout, what):
        deadline = self.clock() + timeout
        while self.clock() < deadline:
            if predicate():
                return
            self.sleep(POLL_INTERVAL)
        raise DemoError(f"{what}을(를) {timeout:.0f}초 기다렸지만 끝나지 않았다.")

    def watch(self, duration=None):
        end = None if duration is None else self.clock() + duration
        self.out("데모가 돈다. Ctrl+C로 끝낸다." if end is None else f"{duration:g}초 동안 돈다.")
        while True:
            if end is not None and self.clock() >= end:
                self.stop_reason = f"{duration:g}초가 지났다"
                return
            if self.check_running():
                return
            try:
                status = self.cli.editor_status()
            except DemoError:
                self.stop_reason = "에디터에 닿지 않는다(닫혔을 수 있다)"
                self.started_play = False
                return
            if status.get("playMode") != "playing":
                self.stop_reason = "에디터에서 Play가 꺼졌다"
                self.started_play = False
                return
            self.sleep(POLL_INTERVAL * 2)

    # 시연 대본(이슈 #212)
    def control_ports(self):
        """입력 이름 → 결함 제어 포트(0이면 없음). 띄운 입력 모두."""
        ports = {self.input.name: self.control_port if self.input.fault_control else 0}
        for feed in self.extra:
            ports[feed.kind.name] = feed.control_port
        return ports

    def wait_director_holds_cuts(self, cursor, session, timeout=DIRECTOR_TIMEOUT, out=None):
        """오퍼레이터 콘솔에 디렉터가 컷을 쥐었다는 줄이 오기를 기다린다. 오면 True, 시간이 지나면 False."""
        out = out or self.out
        deadline = self.clock() + timeout
        while self.clock() < deadline:
            entries, cursor, session = self.cli.console_since(cursor, session)
            line = find_line(entries, (demo_script.DIRECTOR_HOLDS_CUTS,))
            if line:
                out(line)
                return True
            if self.check_running():
                raise SenderStopped()
            self.sleep(POLL_INTERVAL)
        return False

    def running_reason(self):
        """대본 진행 중에 데모가 끝날 이유. 없으면 None."""
        if self.check_running():
            return self.stop_reason
        try:
            status = self.cli.editor_status()
        except DemoError:
            self.started_play = False
            return "에디터에 닿지 않는다(닫혔을 수 있다)"
        if status.get("playMode") != "playing":
            self.started_play = False
            return "에디터에서 Play가 꺼졌다"
        return None

    def run_script(self, script, cursor, session, lead=10.0, tail=5.0, skip=(), controls=None,
                   log_path=DEMO_SCRIPT_LOG):
        """대본대로 진행한다. 실패한 동작 수를 돌려준다. 진행 기록을 log_path에도 쓴다."""
        log_path = Path(log_path)
        log_path.parent.mkdir(parents=True, exist_ok=True)
        with open(log_path, "w", encoding="utf-8") as log:
            def out(line):
                self.out(line)
                log.write(time.strftime("%H:%M:%S ") + line + "\n")
                log.flush()

            out(f"대본: {script.title}, 세션 {self.role_session}, 입력 {', '.join(script.inputs)}"
                + (f", 건너뛸 입력 {', '.join(sorted(skip))}" if skip else ""))
            for name in sorted(skip):
                out(f"알림: {name} 추적기가 없어 {name} 장면에서는 입력을 바꾸지 않는다(이전 입력이 이어진다).")
            if controls is None:
                pid = self.director.pid if self.director is not None else None
                controls = demo_script.LiveControls(self.cli, self.control_ports(), pid,
                                                    clock=self.clock, sleep=self.sleep)
            if script.has_cuts:
                out("디렉터가 세션에 붙어 컷을 쥐기를 기다린다…")
                if not self.wait_director_holds_cuts(cursor, session, out=out):
                    out(f"경고: {DIRECTOR_TIMEOUT:.0f}초 안에 디렉터가 컷을 쥐지 않았다. 컷은 실패로 남고 대본은 그대로 간다.")
            controls.reset(script, out)
            if lead > 0:
                out(f"OBS 녹화를 시작한다. {lead:g}초 뒤 대본이 시작한다.")
                self._count_down(self.clock() + lead, out)
            runner = demo_script.Runner(script, controls, out, clock=self.clock, sleep=self.sleep, skip=skip,
                                        check=self.running_reason)
            try:
                failed = runner.run()
            except demo_script.Stopped as e:
                self.stop_reason = str(e)
                out(f"대본을 멈췄다: {e}")
                return None
            if tail > 0:
                out(f"OBS 녹화를 멈춘다. {tail:g}초 뒤 데모를 끝낸다.")
                if not self._hold(tail):
                    return failed
            self.stop_reason = "대본이 끝났다"
            out(f"기록: {log_path}")
            return failed

    def _count_down(self, end, out, check=False, sleep=None):
        """end(self.clock 기준)까지 5초 단위와 마지막 5초를 센다. check면 1초마다(끝 1초 안은 빼고) 끝날 이유를
        보고, 있으면 stop_reason을 채우고 False."""
        shown = None
        last_check = None
        while True:
            left = end - self.clock()
            if left <= 0:
                return True
            whole = int(left + 0.999)
            if whole != shown and (whole <= 5 or whole % 5 == 0):
                out(f"  {whole}…")
                shown = whole
            # 에디터에 묻는 데 1초 가까이 걸릴 수 있어 시작 1초 안에서는 묻지 않는다(Runner.CHECK_MARGIN과 같다).
            if check and left > demo_script.Runner.CHECK_MARGIN and (
                    last_check is None or self.clock() - last_check >= POLL_INTERVAL):
                last_check = self.clock()
                reason = self.running_reason()
                if reason:
                    self.stop_reason = reason
                    return False
            (sleep or self.sleep)(min(0.1, max(0.0, end - self.clock())))

    def _hold(self, seconds):
        """seconds 동안 데모를 둔다. 끝날 이유가 생기면 stop_reason을 채우고 False."""
        end = self.clock() + seconds
        while self.clock() < end:
            reason = self.running_reason()
            if reason:
                self.stop_reason = reason
                return False
            self.sleep(min(POLL_INTERVAL, max(0.0, end - self.clock())))
        return True

    # 단계 안내(이슈 #220)
    def start_guide(self, script, start_unix):
        """운영자 콘솔의 안내 칸을 켠다. (켰는지, 콘솔이 돌려준 글이나 오류)."""
        code = demo_script.guide_begin_code(script, round(start_unix * 1000))
        try:
            answer = demo_script.eval_text(self.cli.command("script", "eval", "--code", code, timeout=30))
        except DemoError as e:
            return False, str(e)
        return answer == demo_script.GUIDE_STARTED, answer

    def run_guide(self, script, lead=10.0, tail=5.0, log_path=DEMO_GUIDE_LOG, wall=time.time, terminal=None,
                  threaded=True):
        """안내 대본대로 콘솔에 단계를 띄우고 단계마다 시작 시각을 남긴다. 끝까지 가면 True, 콘솔에 안내를 켜지
        못했으면 False(시각 기록은 그래도 끝까지 남긴다), 도중에 데모가 끝나면 None.

        terminal(스트림)을 주면 그 터미널에 기록과 같은 줄(시각 포함)과 남은 초 타이머를 찍는다(GuideTimer). threaded면
        타이머가 따로 돌고, 아니면 이 명령이 기다릴 때마다(self.sleep) 센다(테스트용)."""
        log_path = Path(log_path)
        log_path.parent.mkdir(parents=True, exist_ok=True)
        timer = None
        plain_out = self.out
        with open(log_path, "w", encoding="utf-8") as log:
            def write(line, show=True):
                stamped = f"{clock_stamp(wall())} {line}"
                if not show:
                    pass
                elif timer is not None:
                    timer.line(stamped)  # 터미널과 기록이 같은 시각을 보인다
                else:
                    plain_out(line)
                log.write(stamped + "\n")
                log.flush()

            def out(line):
                write(line)

            def log_only(line):
                write(line, show=False)

            # 콘솔과 이 명령이 같은 순간을 시작으로 센다: 벽시계 시각은 콘솔에, 단조 시계 시각은 Runner와 타이머에.
            start_unix = wall() + lead
            start = self.clock() + lead
            sleep = self.sleep
            if terminal is not None:
                timer = GuideTimer(script, start, terminal, clock=self.clock)
                self.out = lambda *args, **kwargs: timer.line(" ".join(str(a) for a in args))  # 다른 알림도 줄을 지킨다
                if threaded:
                    timer.run_in_background()
                else:
                    def sleep(seconds):
                        timer.tick()
                        self.sleep(seconds)
            out(f"안내 대본: {script.title}, 입력 {self.input.name}, {script.length:g}초, 단계 {len(script.scenes)}개")
            try:
                return self._run_guide_steps(script, lead, tail, log_path, start, start_unix, out,
                                             log_only if timer is not None else out, sleep)
            finally:
                if timer is not None:
                    timer.close()
                    self.out = plain_out

    def _run_guide_steps(self, script, lead, tail, log_path, start, start_unix, out, count_out, sleep):
        shown, answer = self.start_guide(script, start_unix)
        if shown:
            out(f"콘솔 안내를 켰다. 첫 단계 시작 {clock_stamp(start_unix)}")
        else:
            out(f"경고: 콘솔에 안내를 켜지 못했다({answer}). 단계 시각 기록은 그대로 남긴다.")
        if lead > 0:
            out(f"{lead:g}초 뒤 첫 단계가 시작한다.")
            # 터미널 타이머가 있으면 카운트다운 줄은 기록에만 남긴다(터미널은 타이머가 센다).
            if not self._count_down(start, count_out, check=True, sleep=sleep):
                out(f"안내를 멈췄다: {self.stop_reason}")
                return None
        runner = demo_script.Runner(demo_script.guide_steps(script), None, out, clock=self.clock,
                                    sleep=sleep, check=self.running_reason, label="단계",
                                    note=demo_script.next_step_note(script))
        try:
            runner.run(start=start)  # 콘솔과 같은 0초. 콘솔에 묻느라 늦었어도 단계 시각은 밀리지 않는다
        except demo_script.Stopped as e:
            self.stop_reason = str(e)
            out(f"안내를 멈췄다: {e}")
            return None
        if tail > 0:
            out(f"{tail:g}초 뒤 데모를 끝낸다.")
            if not self._hold(tail):
                return None
        self.stop_reason = "안내 대본이 끝났다"
        out(f"기록: {log_path}")
        return shown

    # 끝
    def cleanup(self):
        # 요청 파일과 송신기를 먼저 정리한다. 출력은 그 뒤이고, 터미널이 닫혀 실패해도 넘어간다(self.out).
        self.remove_input_request()
        if self.role_session:
            self.remove_role_request()  # 다음 보통 실행이 역할에 묶이지 않게
        self.stop_director()
        if self.sender is not None and self.sender.poll() is None:
            self.sender.send_signal(signal.SIGINT)  # 송신기는 Ctrl+C로 보낸 수를 찍고 끝난다
            try:
                self.sender.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.sender.kill()
                self.sender.wait()
        if self.sender is not None:
            self.out(f"{self.input.label} 멈춤: 종료 코드 {self.sender.returncode}")
        if self.sender_log is not None:
            self.sender_log.close()
            self.sender_log = None
        for feed in self.extra:
            if feed.process is not None and feed.process.poll() is None:
                feed.process.send_signal(signal.SIGINT)
                try:
                    feed.process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    feed.process.kill()
                    feed.process.wait()
            if feed.process is not None:
                self.out(f"{feed.kind.label} 멈춤({feed.kind.name}): 종료 코드 {feed.process.returncode}")
            if feed.log is not None:
                feed.log.close()
                feed.log = None
        if self.started_play:
            try:
                self.cli.command("editor.playmode", "stop")
                self.out("Play 모드를 껐다.")
            except DemoError as e:
                self.out(f"Play 모드를 끄지 못했다: {e}")
            self.started_play = False
        if self.opened_editor and self.batchmode:
            self.cli.close()
            self.out("이 명령이 연 batchmode 에디터를 닫았다.")
            self.opened_editor = False


def clock_stamp(unix):
    """벽시계 시각을 HH:MM:SS.mmm(현지 시각)으로. 녹화와 추적기 로그를 단계에 맞춰 볼 때 쓴다."""
    ms = int(round(unix * 1000))
    return time.strftime("%H:%M:%S", time.localtime(ms // 1000)) + f".{ms % 1000:03d}"


VMC_OUTPUT_STARTED = "sending"
DEFAULT_VMC_OUT = ("127.0.0.1", 39540)  # 무대가 VMC를 받는 39539(VmcUdpMotionSource.DefaultPort)의 한 칸 옆
_VMC_OUTPUT_FIND = (
    "var stage = UnityEngine.Object.FindFirstObjectByType<VirtualLive.Stage.StageBootstrap>();\n"
    "if (stage == null) return \"no-stage\";\n"
)


def vmc_output_code(host, port):
    """무대 GameObject에 VmcMotionOutput을 붙이고(있으면 그것을) 주소와 포트를 정해 켜는 C#. 답은 'sending'이나 이유."""
    return (
        _VMC_OUTPUT_FIND
        + "var output = stage.GetComponent<VirtualLive.Output.VmcMotionOutput>();\n"
        "if (output == null) output = stage.gameObject.AddComponent<VirtualLive.Output.VmcMotionOutput>();\n"
        "output.Retargeter = stage.Retargeter;\n"
        f"output.Host = {demo_script.csharp_string(host)};\n"
        f"output.Port = {int(port)};\n"
        "output.Sending = true;\n"
        "return \"" + VMC_OUTPUT_STARTED + "\";\n"
    )


VMC_OUTPUT_STATUS_CODE = (
    _VMC_OUTPUT_FIND
    + "var output = stage.GetComponent<VirtualLive.Output.VmcMotionOutput>();\n"
    "if (output == null) return \"no-output\";\n"
    "return \"open \" + output.IsOpen + \", frames \" + output.FramesSent + \", datagrams \" + output.DatagramsSent"
    " + \", largest \" + output.LargestDatagram + \" bytes, send errors \" + output.SendErrorCount"
    " + \", self loop \" + output.IsSelfLoop;\n"
)

# 이 기기로 보는 주소(VmcMotionOutput.IsLocalAddress의 루프백과 0.0.0.0. 네트워크 인터페이스 주소는 그 컴포넌트가
# 경고하고 보내지 않는다). 무대가 받는 포트로 보내면 자기 출력을 다시 받는다.
_LOCAL_PREFIXES = ("127.",)
_LOCAL_HOSTS = ("0.0.0.0",)


def parse_vmc_out(text):
    """--vmc-out의 'HOST:PORT' 또는 'PORT'를 (주소, 포트)로. IPv4 주소와 1~65535 포트만. 틀리면 DemoError."""
    host, port = DEFAULT_VMC_OUT[0], text.strip()
    if ":" in port:
        host, port = port.rsplit(":", 1)
    parts = host.split(".")
    if len(parts) != 4 or not all(p.isdigit() and 0 <= int(p) <= 255 for p in parts):
        raise DemoError(f"--vmc-out의 주소가 IPv4 주소가 아니다: {host!r}. 예: --vmc-out 127.0.0.1:39540")
    if not port.isdigit() or not 1 <= int(port) <= 65535:
        raise DemoError(f"--vmc-out의 포트가 틀렸다: {port!r}. 1~65535로 준다")
    return host, int(port)


def vmc_out_loops_back(vmc_out, kinds, ports):
    """VMC 출력이 무대가 VMC로 받는 포트(이 기기)로 가면 True. 무대가 자기 출력을 다시 받게 된다."""
    host, port = vmc_out
    local = host.startswith(_LOCAL_PREFIXES) or host in _LOCAL_HOSTS
    return local and any(kind.name == "vmc" and p == port for kind, p in zip(kinds, ports))


def fault_args(args):
    """run_demo의 결함 옵션을 송신기 인자로 바꾼다. 결함이 없으면 빈 목록이다(시드만으로는 넘기지 않는다)."""
    out = []
    if args.fault_dropout:
        out += ["--fault-dropout", args.fault_dropout]
    for occlusion in args.fault_occlusion:
        out += ["--fault-occlusion", occlusion]
    for jitter in args.fault_jitter:
        out += ["--fault-jitter", jitter]
    if out and args.seed is not None:
        out = ["--seed", str(args.seed)] + out
    return out


class StopSignal(KeyboardInterrupt):
    """SIGTERM, SIGHUP. Ctrl+C(KeyboardInterrupt)와 같은 정리 경로로 간다."""


def _stop(signum, _frame):
    raise StopSignal(signal.Signals(signum).name)


# SIGTERM과 SIGHUP(터미널 창을 닫음)도 Ctrl+C처럼 정리하고 끝낸다. 송신기를 멈추고 요청 파일을 지운다.
# 송신기는 새 세션이라 터미널이 닫혀도 SIGHUP을 받지 않으므로, 여기서 정리하지 않으면 남는다.
STOP_SIGNALS = (signal.SIGTERM, signal.SIGHUP)


def install_stop_signals(set_handler=signal.signal):
    for sig in STOP_SIGNALS:
        set_handler(sig, _stop)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--clip", default=str(DEFAULT_CLIP),
                        help="보낼 BVH (기본: 짧은 춤 클립 dataset-1_dance-short_normal_001)")
    which = parser.add_mutually_exclusive_group()
    which.add_argument("--input", choices=sorted(INPUTS),
                       help="송신 형식과 무대 입력 (기본 bvh. mvn은 MVN 실시간 스트림 형식, vmc는 VMC 프로토콜, "
                            "webcam은 송신기 대신 웹캠 추적기)")
    which.add_argument("--inputs", metavar="A,B",
                       help="송신기 여러 개를 함께 띄운다 (예: bvh,vmc). 첫 입력으로 시작하고 운영자 콘솔에서 Play 중에 "
                            "바꾼다. 입력마다 제 기본 포트를 쓴다")
    parser.add_argument("--port", type=int,
                        help="송신 포트이자 무대가 받는 포트 (기본: bvh 39600, mvn 9763, vmc 39539, webcam 39700)")
    parser.add_argument("--camera", type=int, default=0, help="--input webcam에서 추적기가 읽을 카메라 번호 (기본 0)")
    parser.add_argument("--webcam-video", metavar="FILE",
                        help="웹캠 추적기가 카메라 대신 이 영상을 처음부터 되풀이해 읽는다(시연 녹화, 이슈 #259)")
    parser.add_argument("--duration", type=float, help="무대가 준비된 뒤 이 초만큼 돌고 끝낸다 (기본: Ctrl+C까지)")
    parser.add_argument("--batchmode", action="store_true",
                        help="에디터가 없을 때 창 없이 연다. 끝날 때 그 에디터를 닫는다")
    parser.add_argument("--capture", metavar="DIR", help="무대가 준비되면 출력 카메라 화면 세 장을 2초 간격으로 저장한다")
    parser.add_argument("--open-timeout", type=float, default=600, help="에디터를 열 때 기다리는 초 (기본 600)")
    parser.add_argument("--seed", type=int, help="송신기 결함 난수의 시드 (기본 0)")
    parser.add_argument("--fault-dropout", metavar="RATE:SECONDS", help="송신기 끊김 결함 (예: 0.05:0.5)")
    parser.add_argument("--fault-occlusion", action="append", default=[], metavar="GROUP:RATE:SECONDS",
                        help="송신기 가림 결함, 여러 번 줄 수 있다 (예: left-arm:0.1:1.0)")
    parser.add_argument("--fault-jitter", action="append", default=[], metavar="GROUP:DEGREES[:RATE:SECONDS]",
                        help="송신기 떨림 결함, 여러 번 줄 수 있다 (예: all:2)")
    parser.add_argument("--control-port", type=int,
                        help=f"송신기의 결함 제어 포트 (기본 {DEFAULT_CONTROL_PORT}, 운영자 콘솔의 기본). 0이면 열지 않는다. "
                             "webcam에는 없다")
    parser.add_argument("--role-session", action="store_true",
                        help="에디터를 오퍼레이터로, 맥용 빌드를 디렉터로 같은 Photon 세션에 띄운다")
    parser.add_argument("--session", metavar="NAME",
                        help="--role-session의 세션 이름 (출력 가능한 ASCII 1~64자. 기본: 실행마다 새로 만든다)")
    parser.add_argument("--receive-impairment", choices=IMPAIRMENT_PRESETS, metavar="PRESET",
                        help="--role-session에서 디렉터가 받은 포즈에 거는 받는 쪽 흔들림 흉내 "
                             f"({', '.join(IMPAIRMENT_PRESETS)}). 실제 길은 Tools/net_impair.py")
    parser.add_argument("--demo-script", metavar="FILE",
                        help="시연 대본(JSON)대로 입력 전환, 결함, 클린업 단추, 디렉터 컷을 넣는다 (--role-session과 함께. "
                             "예: Tools/demo_scripts/m5.json)")
    parser.add_argument("--guide", metavar="FILE",
                        help="단계 안내 대본(JSON)의 남은 시간과 지금·다음 동작을 운영자 콘솔에 띄우고 단계 시작 시각을 "
                             "Logs/demo-guide.log에 남긴다. 실행 시간은 대본이 정한다 "
                             "(예: --input webcam --guide Tools/demo_scripts/webcam-check.json)")
    parser.add_argument("--demo-lead", type=float, default=10.0,
                        help="--demo-script, --guide: 준비가 끝난 뒤 대본을 시작하기까지 세는 초 "
                             "(기본 10, 이 사이에 OBS 녹화 시작이나 자리 잡기)")
    parser.add_argument("--demo-tail", type=float, default=5.0,
                        help="--demo-script, --guide: 대본이 끝난 뒤 데모를 끝내기까지 기다리는 초 (기본 5)")
    parser.add_argument("--skip-webcam", action="store_true",
                        help="--demo-script: 웹캠 추적기를 띄우지 않고 웹캠 장면의 입력 전환을 건너뛴다(리허설). "
                             "--guide: 추적기를 띄우지 않는다(무대의 webcam 입력은 기다리는 중)")
    parser.add_argument("--external", action="store_true",
                        help="송신기를 띄우지 않고 무대가 --input의 포트(127.0.0.1)에서 외부 도구가 보내는 것을 받는다 "
                             "(예: --input vmc --external, 이슈 #161)")
    parser.add_argument("--vmc-out", nargs="?", const=f"{DEFAULT_VMC_OUT[0]}:{DEFAULT_VMC_OUT[1]}",
                        metavar="[HOST:]PORT",
                        help="무대가 준비되면 VMC 출력(VmcMotionOutput)을 붙여 이 주소로 보낸다 "
                             f"(값 없이 주면 {DEFAULT_VMC_OUT[0]}:{DEFAULT_VMC_OUT[1]}, 이슈 #161)")
    args = parser.parse_args(argv)

    if args.webcam_video is not None and args.skip_webcam:
        print("--webcam-video와 --skip-webcam은 함께 주지 않는다.", file=sys.stderr)
        return 2
    if args.webcam_video is not None and not Path(args.webcam_video).is_file():
        print(f"--webcam-video 파일이 없다: {args.webcam_video}", file=sys.stderr)
        return 2
    vmc_out = None
    if args.vmc_out is not None:
        try:
            vmc_out = parse_vmc_out(args.vmc_out)
        except DemoError as e:
            print(e, file=sys.stderr)
            return 2
    if args.external:
        if args.inputs or args.demo_script is not None:
            print("--external은 --input 하나와 함께 준다(--inputs, --demo-script와 함께 주지 않는다).", file=sys.stderr)
            return 2
        if fault_args(args) or args.seed is not None or args.control_port:
            print("--external은 송신기를 띄우지 않으므로 결함 옵션(--seed, --fault-*)과 --control-port가 없다. "
                  "빼고 다시 실행한다.", file=sys.stderr)
            return 2

    script = None
    guide = None
    skip = set()
    if args.guide is not None:
        if args.demo_script is not None:
            print("--guide와 --demo-script는 함께 주지 않는다.", file=sys.stderr)
            return 2
        if args.inputs or args.duration is not None:
            print("--guide에는 --inputs, --duration을 주지 않는다. 안내 대본이 정한다.", file=sys.stderr)
            return 2
        if args.demo_lead < 0 or args.demo_tail < 0:
            print("--demo-lead와 --demo-tail은 0 이상이다.", file=sys.stderr)
            return 2
        try:
            guide = demo_script.load_guide(args.guide, tuple(INPUTS))
        except demo_script.ScriptError as e:
            print(f"안내 대본 오류: {e}", file=sys.stderr)
            return 2
        name = guide.inputs[0]
        if args.input and args.input != name:
            print(f"안내 대본은 {name} 입력용이다. --input {args.input}과 다르다.", file=sys.stderr)
            return 2
        args.input = name
        try:
            sys.stdout.reconfigure(line_buffering=True)  # 파이프나 `!`여도 준비 줄부터 바로 보이게(이슈 #222)
        except (AttributeError, ValueError):
            pass
        if args.skip_webcam:
            if not INPUTS[name].tracker:
                print("--skip-webcam은 웹캠 입력에만 준다.", file=sys.stderr)
                return 2
            skip.add(name)
    elif args.demo_script is not None:
        if not args.role_session:
            print("--demo-script는 --role-session과 함께 준다(디렉터 컷이 대본에 있다).", file=sys.stderr)
            return 2
        if args.input or args.inputs or args.duration is not None:
            print("--demo-script에는 --input, --inputs, --duration을 주지 않는다. 대본이 정한다.", file=sys.stderr)
            return 2
        if args.demo_lead < 0 or args.demo_tail < 0:
            print("--demo-lead와 --demo-tail은 0 이상이다.", file=sys.stderr)
            return 2
        try:
            script = demo_script.load(args.demo_script, tuple(INPUTS))
        except demo_script.ScriptError as e:
            print(f"대본 오류: {e}", file=sys.stderr)
            return 2
        names = script.inputs
        for name in names:
            kind = INPUTS[name]
            if not kind.tracker:
                continue
            missing = missing_prerequisites(ROOT, args.clip, kind)
            if args.skip_webcam or missing:
                skip.add(name)
                why = "--skip-webcam" if args.skip_webcam else "; ".join(what for what, _ in missing)
                print(f"알림: {name} 장면을 건너뛴다({why}). 추적기를 띄우지 않고 그 장면은 이전 입력으로 지나간다.")
        if names[0] in skip:
            print(f"대본의 시작 입력({names[0]})을 건너뛸 수 없다.", file=sys.stderr)
            return 2
        args.inputs = ",".join(name for name in names if name not in skip)
    elif args.skip_webcam:
        print("--skip-webcam은 --demo-script나 --guide와 함께 준다.", file=sys.stderr)
        return 2

    if not args.role_session and (args.session is not None or args.receive_impairment):
        print("--session과 --receive-impairment는 --role-session과 함께 준다.", file=sys.stderr)
        return 2
    session = None
    if args.role_session:
        session = args.session if args.session is not None else new_session_name()
        if not valid_session_name(session):
            print(f"세션 이름이 틀렸다: {session!r}. 출력 가능한 ASCII 1~{MAX_SESSION_NAME}자, 공백 없이 준다.",
                  file=sys.stderr)
            return 2

    if args.inputs is not None:
        try:
            kinds = parse_inputs(args.inputs)
        except DemoError as e:
            print(e, file=sys.stderr)
            return 2
    else:
        kinds = [INPUTS[args.input or DEFAULT_INPUT]]
    if len(kinds) > 1 and args.port:
        print("--port는 입력이 하나일 때만 준다. --inputs의 입력은 저마다 기본 포트를 쓴다.", file=sys.stderr)
        return 2
    kind = kinds[0]
    if args.external and kind.tracker:
        print("--external은 송신기 입력(bvh, mvn, vmc)에만 준다. 웹캠은 추적기가 보낸다.", file=sys.stderr)
        return 2
    faults = fault_args(args)
    if all(k.tracker for k in kinds) and (faults or args.seed is not None or args.control_port):
        print("웹캠 추적기는 실제 입력이라 결함 옵션(--seed, --fault-*)과 --control-port가 없다. "
              "빼고 다시 실행한다.", file=sys.stderr)
        return 2
    base_control = DEFAULT_CONTROL_PORT if args.control_port is None else args.control_port
    ports = [args.port or kind.port] + [k.port for k in kinds[1:]]
    control_ports = assign_control_ports(kinds, base_control)
    control_port = 0 if args.external else control_ports[0]
    extra = [Feed(k, p, c) for k, p, c in zip(kinds[1:], ports[1:], control_ports[1:])]
    if vmc_out is not None and vmc_out_loops_back(vmc_out, kinds, ports):
        print(f"--vmc-out {vmc_out[0]}:{vmc_out[1]}은 무대가 VMC를 받는 포트와 같아 무대가 자기 출력을 다시 받는다. "
              f"다른 포트(기본 {DEFAULT_VMC_OUT[1]})를 주거나 무대 입력을 vmc가 아닌 것으로 띄운다.", file=sys.stderr)
        return 2

    missing = []
    for k in kinds:
        if args.external:
            found = missing_prerequisites(ROOT, args.clip, k, with_sender=False)  # 송신기가 없으니 아바타만 본다
        elif k.name in skip:
            found = missing_prerequisites(ROOT, args.clip, k, with_tracker=False)
        else:
            found = missing_prerequisites(ROOT, args.clip, k)
        for item in found:
            if item not in missing:
                missing.append(item)
    if args.role_session:
        build = missing_director_build(ROOT)
        if build:
            missing.append(build)
    if missing:
        print("데모에 필요한 파일이 없다. 프로젝트 루트에서 아래 명령으로 준비한 뒤 다시 실행한다.", file=sys.stderr)
        for what, command in missing:
            print(f"  - {what}: {command}", file=sys.stderr)
        return 2
    # 송신기가 bind하는 결함 제어 포트가 비었는지 본다. 앞 데모의 송신기가 아직 쥐고 있으면 몇 초 기다리고,
    # 그래도 차 있으면 에디터, 송신기, Play 어느 것도 띄우지 않고 멈춘다(이슈 #253).
    bound = [] if args.external else [c for k, c in zip(kinds, control_ports)
                                      if c and k.name not in skip]
    busy = wait_ports_free(bound, timeout=PORT_WAIT, waiting=lambda ports: say(
        f"결함 제어 포트(UDP {', '.join(map(str, ports))})가 아직 차 있다. 앞 데모의 송신기가 놓기를 "
        f"{PORT_WAIT:g}초까지 기다린다…"))
    if busy:
        print(busy_ports_message(busy, timeout=PORT_WAIT), file=sys.stderr)
        return 2
    exe = find_unity_cli()
    if exe is None:
        print("Unity CLI(`unity`)를 찾지 못했다. Docs/Environment.md의 도구 표를 본다.", file=sys.stderr)
        return 2

    demo = Demo(UnityCli(exe, ROOT), ROOT, args.clip, ports[0], args.batchmode,
                fault_args=faults, control_port=control_port, input_kind=kind, camera=args.camera,
                extra_inputs=extra, role_session=session, impairment=args.receive_impairment,
                skip_tracker=guide is not None and kind.name in skip, external=args.external, vmc_out=vmc_out,
                webcam_video=args.webcam_video)
    install_stop_signals()
    code = 0
    try:
        demo.ensure_editor(args.open_timeout)
        demo.start_sender(ROOT / "Logs" / "demo-sender.log")
        demo.write_input_request()
        demo.write_role_request()
        cursor, console_session = demo.enter_play()
        demo.wait_stage_ready(cursor, console_session)
        if demo.vmc_out is not None:
            demo.start_vmc_output()
        if demo.role_session:
            demo.start_director()
        if args.capture:
            demo.capture(args.capture)
        if script is not None:
            failed = demo.run_script(script, cursor, console_session, lead=args.demo_lead, tail=args.demo_tail,
                                     skip=skip)
            if failed is None or failed:
                code = 1  # 대본을 끝까지 못 갔거나 동작이 실패했다. 기록은 Logs/demo-script.log
        elif guide is not None:
            if not demo.run_guide(guide, lead=args.demo_lead, tail=args.demo_tail, terminal=sys.stdout):
                code = 1  # 콘솔에 안내를 켜지 못했거나 끝까지 못 갔다. 기록은 Logs/demo-guide.log
        else:
            demo.watch(args.duration)
        if demo.sender_failed:
            code = 1
    except SenderStopped:
        code = 1  # 이유(추적기가 찍은 줄)는 아래 "끝낸다:" 한 줄에 있다
    except StopSignal as e:
        demo.stop_reason = str(e)
    except KeyboardInterrupt:
        demo.stop_reason = "Ctrl+C"
    except DemoError as e:
        say(f"오류: {e}", file=sys.stderr)
        code = 1
    finally:
        if demo.stop_reason:
            say(f"끝낸다: {demo.stop_reason}")
        demo.cleanup()
    return code


if __name__ == "__main__":
    sys.exit(main())
