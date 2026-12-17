#!/usr/bin/env bash
# Photon Fusion SDK를 프로젝트에 가져온다.
#
# SDK는 재배포 조건이 분명하지 않아 저장소에 없다. Photon에 로그인한 브라우저로
# https://doc.photonengine.com/fusion/current/getting-started/sdk-download 에서
# 아래 버전의 .unitypackage를 받은 뒤 그 경로를 넘긴다.
#
#   Tools/import_photon_fusion.sh ~/Downloads/photon-fusion-2.1.4-stable-2500.unitypackage
#
# Unity 에디터가 이 프로젝트를 열고 있으면 실패한다. 먼저 닫는다.
set -euo pipefail

EXPECTED_NAME="photon-fusion-2.1.4-stable-2500.unitypackage"
EXPECTED_SHA256="fa390a5b1e976d926906bff4c03077dd1fdbb9ba69d6fe9d8333a2b2211174eb"
UNITY="${UNITY_EDITOR:-/Applications/Unity/Hub/Editor/6000.7.0f1/Unity.app/Contents/MacOS/Unity}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"

pkg="${1:?usage: $0 <path to $EXPECTED_NAME>}"
[ -f "$pkg" ] || { echo "not found: $pkg" >&2; exit 1; }

actual="$(shasum -a 256 "$pkg" | cut -d' ' -f1)"
if [ "$actual" != "$EXPECTED_SHA256" ]; then
  echo "sha256 mismatch: expected $EXPECTED_NAME ($EXPECTED_SHA256), got $actual" >&2
  exit 1
fi

mkdir -p "$ROOT/Logs"
echo "importing $EXPECTED_NAME"
# 역할 세션과 Fusion 테스트는 SDK가 있을 때만 컴파일되므로(FusionTestsGate) 갓 클론한 상태에서도 컴파일 오류 없이 가져온다.
"$UNITY" -batchmode -nographics -quit -projectPath "$ROOT" \
  -importPackage "$pkg" -logFile "$ROOT/Logs/import-photon-fusion.log"

# 첫 가져오기에서는 Fusion이 설정 파일을 만들며 InitializeOnLoad 오류를 찍는다.
# 한 번 더 열어 그 오류가 사라졌는지 본다. 이때 FusionTestsGate가 역할 세션과 Fusion 테스트의 csc.rsp를 만든다.
"$UNITY" -batchmode -nographics -quit -projectPath "$ROOT" \
  -logFile "$ROOT/Logs/import-photon-fusion-reopen.log"
if grep -qE 'error CS|Exception while executing InitializeOnLoad' "$ROOT/Logs/import-photon-fusion-reopen.log"; then
  echo "errors after import: see Logs/import-photon-fusion-reopen.log" >&2
  exit 1
fi
echo "done"
