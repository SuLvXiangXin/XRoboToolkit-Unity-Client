#!/usr/bin/env bash
# Exercise the receiver class from the installed APK on real Android GLES.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
SERIAL="${1:?device serial required}"
HOST="${2:?sender host required}"
PORT="${3:-13579}"
SECONDS_TO_RUN="${4:-10}"
EXPECTED="${5:-}"
[[ "$HOST" =~ ^[a-zA-Z0-9.:-]+$ && "$PORT" =~ ^[0-9]+$ && "$SECONDS_TO_RUN" =~ ^[0-9]+$ ]]
[[ -z "$EXPECTED" || "$EXPECTED" =~ ^(left_half|right_half|full)$ ]]
ANDROID="$(dirname "${UNITY_EDITOR:-$HOME/.local/share/rpd-unity/editor/Editor/Unity}")/Data/PlaybackEngines/AndroidPlayer"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
unzip -p "$ROOT/Assets/Plugins/Android/fbolibrary.aar" classes.jar > "$TMP/fbo.jar"
mkdir "$TMP/classes" "$TMP/dex"
"$ANDROID/OpenJDK/bin/javac" -source 8 -target 8 \
  -classpath "$ANDROID/SDK/platforms/android-31/android.jar:$TMP/fbo.jar" -d "$TMP/classes" \
  "$ROOT/Assets/Plugins/Android/GenericVideoReceiver.java" "$ROOT/Tools/jpeg_receiver/JpegProbe.java"
"$ANDROID/SDK/build-tools/32.0.0/d8" --lib "$ANDROID/SDK/platforms/android-31/android.jar" \
  --output "$TMP/dex/probe.jar" "$TMP/classes/JpegProbe.class"
adb -s "$SERIAL" push "$TMP/dex/probe.jar" /data/local/tmp/pico-jpeg-probe.jar
APK="$(adb -s "$SERIAL" shell pm path com.xrobotoolkit.client.genericvideo | tr -d '\r' | sed -n 's/^package://p')"
[[ "$APK" == /data/app/*/base.apk && "$APK" != *' '* ]]
args=("$HOST" "$PORT" "$SECONDS_TO_RUN")
[[ -z "$EXPECTED" ]] || args+=("$EXPECTED")
adb -s "$SERIAL" shell "CLASSPATH=/data/local/tmp/pico-jpeg-probe.jar:$APK" app_process /system/bin JpegProbe "${args[@]}"
