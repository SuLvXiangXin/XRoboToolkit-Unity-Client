#!/usr/bin/env bash
# Rebuild Java-only receiver changes using an existing Unity Android export.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
EXPORT="${UNITY_ANDROID_EXPORT:-$ROOT/Library/Bee/Android/Prj/IL2CPP/Gradle}"
EDITOR="${UNITY_EDITOR:-$HOME/.local/share/rpd-unity/editor/Editor/Unity}"
ANDROID="$(dirname "$EDITOR")/Data/PlaybackEngines/AndroidPlayer"
JAVA_HOME="${JAVA_HOME:-$ANDROID/OpenJDK}"
export JAVA_HOME
if [[ ! -f "$EXPORT/launcher/build.gradle" || ! -d "$EXPORT/unityLibrary/src/main/assets/bin" ]]; then
  echo "Existing Unity Android export required. Build with GenericVideoBuilder.BuildBatch first." >&2
  exit 1
fi
python3 - "$ROOT" "$EXPORT" <<'PY'
from pathlib import Path
import shutil, sys
root, export = map(Path, sys.argv[1:])
p = export / 'launcher/build.gradle'
s = p.read_text()
if "applicationId 'com.xrobotoolkit.client.genericvideo'" not in s:
    raise SystemExit('Expected GENERIC video Android export; refusing to rebuild another app')
shutil.copyfile(root / 'Assets/Plugins/Android/GenericVideoReceiver.java',
               export / 'unityLibrary/src/main/java/com/xrobotoolkit/video/GenericVideoReceiver.java')
PY
"$JAVA_HOME/bin/java" -classpath "$ANDROID/Tools/gradle/lib/*" org.gradle.launcher.GradleMain \
  -p "$EXPORT" --offline --no-daemon :launcher:assembleRelease
OUTPUT="${XRBT_VIDEO_APK:-$ROOT/Builds/XRoboToolkit-GenericVideo.apk}"
mkdir -p "$(dirname "$OUTPUT")"
cp "$EXPORT/launcher/build/outputs/apk/release/launcher-release.apk" "$OUTPUT"
sha256sum "$OUTPUT"
