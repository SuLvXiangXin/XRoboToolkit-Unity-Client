#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
serial="${1:?device serial required}"
host="${2:?sender host required}"
port="${3:-13579}"
expected="${4:-}"
[[ "$host" =~ ^[a-zA-Z0-9.:-]+$ && "$port" =~ ^[0-9]+$ ]]
[[ -z "$expected" || "$expected" == fixture ]]
android="$(dirname "${UNITY_EDITOR:-$HOME/.local/share/rpd-unity/editor/Editor/Unity}")/Data/PlaybackEngines/AndroidPlayer"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
unzip -p "$root/Assets/Plugins/Android/fbolibrary.aar" classes.jar > "$work/fbo.jar"
mkdir "$work/classes" "$work/dex"
"$android/OpenJDK/bin/javac" -source 8 -target 8 \
  -classpath "$android/SDK/platforms/android-31/android.jar:$work/fbo.jar" -d "$work/classes" \
  "$root/Assets/Plugins/Android/GenericVideoReceiver.java" "$root/Tools/jpeg_receiver/MultiCameraProbe.java"
"$android/SDK/build-tools/32.0.0/d8" --lib "$android/SDK/platforms/android-31/android.jar" \
  --output "$work/dex/probe.jar" "$work/classes/MultiCameraProbe.class"
adb -s "$serial" push "$work/dex/probe.jar" /data/local/tmp/pico-multicamera-probe.jar
apk="$(adb -s "$serial" shell pm path com.xrobotoolkit.client.genericvideo </dev/null | tr -d '\r' | sed -n 's/^package://p')"
[[ "$apk" == /data/app/*/base.apk && "$apk" != *' '* ]]
adb -s "$serial" shell "CLASSPATH=/data/local/tmp/pico-multicamera-probe.jar:$apk" \
  app_process /system/bin MultiCameraProbe "$host" "$port" "$expected" </dev/null
