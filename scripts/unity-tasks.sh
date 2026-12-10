#!/usr/bin/env bash
# Headless Unity tasks for the UN SDG Discovery Hall project.
#
# Usage:
#   ./scripts/unity-tasks.sh setup        # URP + media download + build scene + XR config
#   ./scripts/unity-tasks.sh build-quest  # Android APK -> Builds/SDGDiscoveryHall.apk
#   ./scripts/unity-tasks.sh build-webgl  # WebGL player -> Builds/WebGL/
#   ./scripts/unity-tasks.sh build-webxr  # Browser VR (WebXR) -> Builds/WebXR/ (the build uploaded to VERA)
#   ./scripts/unity-tasks.sh build-pages  # Public copy without VERA sign-in -> Builds/Pages/WebXR/ (see scripts/deploy-pages.sh)
#   ./scripts/unity-tasks.sh screenshots  # 1920x1080 PNGs -> Screenshots/ (needs a GPU)
#
# Unity is located via $UNITY_PATH, or auto-detected from the Unity Hub
# default install locations for the project's editor version.
set -euo pipefail

PROJECT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="$(sed -n 's/^m_EditorVersion: //p' "$PROJECT_ROOT/ProjectSettings/ProjectVersion.txt")"

find_unity() {
  if [[ -n "${UNITY_PATH:-}" ]]; then
    echo "$UNITY_PATH"
    return
  fi
  local candidates=(
    "/Applications/Unity/Hub/Editor/$VERSION/Unity.app/Contents/MacOS/Unity"
    "$HOME/Unity/Hub/Editor/$VERSION/Editor/Unity"
    "/opt/unityhub/Editor/$VERSION/Editor/Unity"
    "/c/Program Files/Unity/Hub/Editor/$VERSION/Editor/Unity.exe"
    "C:/Program Files/Unity/Hub/Editor/$VERSION/Editor/Unity.exe"
  )
  for c in "${candidates[@]}"; do
    if [[ -x "$c" || -f "$c" ]]; then
      echo "$c"
      return
    fi
  done
  echo "ERROR: Unity $VERSION not found. Set UNITY_PATH to your Unity executable." >&2
  exit 1
}

# Build tasks pass their platform as $2. Unity must start on that platform:
# switching during the build leaves editor code compiled for the old one, and a
# web build made right after a Quest build then renders black in VR.
run_unity() {
  local method="$1"
  local target="${2:-}"
  local unity
  unity="$(find_unity)"
  echo ">> Unity: $unity"
  echo ">> Method: $method  (log streaming below; first run imports packages and can take a while)"
  "$unity" -batchmode -nographics -quit \
    -projectPath "$PROJECT_ROOT" \
    ${target:+-buildTarget "$target"} \
    -executeMethod "$method" \
    -logFile -
}

# Screenshot capture renders cameras, so it must NOT pass -nographics.
run_unity_graphics() {
  local method="$1"
  local unity
  unity="$(find_unity)"
  echo ">> Unity: $unity"
  echo ">> Method: $method  (graphics on; first run imports packages and can take a while)"
  "$unity" -batchmode -quit \
    -projectPath "$PROJECT_ROOT" \
    -executeMethod "$method" \
    -logFile -
}

# The public Pages copy must not carry the VERA sign-in files, which ship inside
# the build. It is built from a throwaway copy of the project with them removed,
# so this checkout and its sign-in are never touched. (VERA clears its editor
# PlayerPrefs when the files are missing; it reloads them from this checkout the
# next time Unity opens it.)
build_pages() {
  local source="$PROJECT_ROOT"
  local copy="$source/Builds/pages-project"
  rm -rf "$copy" "$source/Builds/Pages"
  mkdir -p "$copy" "$source/Builds/Pages"
  local item
  for item in Assets Packages ProjectSettings Library tools upload.config.json; do
    [[ -e "$source/$item" ]] || continue
    # -c clones on macOS (instant, no extra space); fall back to a real copy.
    cp -cR "$source/$item" "$copy/$item" 2>/dev/null || cp -R "$source/$item" "$copy/$item"
  done
  rm -f "$copy"/Assets/VERA/Authentication/*/VERA*Authentication.json*
  PROJECT_ROOT="$copy"
  run_unity NSFGrant.EditorTools.CiTools.BuildWebXR WebGL
  PROJECT_ROOT="$source"
  mv "$copy/Builds/WebXR" "$source/Builds/Pages/WebXR"
  rm -rf "$copy"
}

# Renders VERA session data into replay videos, path maps and a digest CSV.
# Usage: replay-videos <folder of VERA data> [output folder] [extra Unity args]
replay_videos() {
  local input="${1:-}"
  [[ -n "$input" ]] || { echo "Usage: $0 replay-videos <VERA data folder> [output folder]" >&2; exit 64; }
  input="$(cd "$input" && pwd)"
  local output="${2:-$input/replays}"
  shift; [[ $# -gt 0 ]] && shift
  mkdir -p "$output"; output="$(cd "$output" && pwd)"
  local unity
  unity="$(find_unity)"
  echo ">> Replays: $input -> $output"
  "$unity" -batchmode -quit \
    -projectPath "$PROJECT_ROOT" \
    -executeMethod NSFGrant.EditorTools.Replay.SessionReplayVideos.RenderAll \
    -replayIn "$input" -replayOut "$output" "$@" \
    -logFile -
}

case "${1:-}" in
  build-pages)  build_pages ;;
  setup)        run_unity NSFGrant.EditorTools.CiTools.SetupProject ;;
  build-quest)  run_unity NSFGrant.EditorTools.CiTools.BuildQuest Android ;;
  build-webgl)  run_unity NSFGrant.EditorTools.CiTools.BuildWebGL WebGL ;;
  build-webxr)  run_unity NSFGrant.EditorTools.CiTools.BuildWebXR WebGL ;;
  screenshots)  run_unity_graphics NSFGrant.EditorTools.SceneScreenshotCapture.CaptureAll ;;
  replay-videos) shift; replay_videos "$@" ;;
  *)
    echo "Usage: $0 {setup|build-quest|build-webgl|build-webxr|build-pages|screenshots|replay-videos <dir> [out]}" >&2
    exit 64
    ;;
esac
