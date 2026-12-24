#!/usr/bin/env bash
# Compile the actual Java discovery class on the workstation and verify the TCP sender.
set -euo pipefail
cd "$(dirname "$0")/../.."
editor="${UNITY_EDITOR:-$HOME/.local/share/rpd-unity/editor/Editor/Unity}"
android="$(dirname "$editor")/Data/PlaybackEngines/AndroidPlayer"
jdk="${JAVA_HOME:-$android/OpenJDK}"
json="${JSON_JAR:-$(find "$HOME/.gradle/caches/modules-2/files-2.1/org.json/json" -name '*.jar' -print -quit)}"
work="$(mktemp -d)"
trap 'rm -r -- "$work"' EXIT
unzip -p Assets/Plugins/Android/fbolibrary.aar classes.jar > "$work/fbo.jar"
cp="$json:$work/fbo.jar:$android/SDK/platforms/android-31/android.jar"
"$jdk/bin/javac" -cp "$cp" -d "$work" Assets/Plugins/Android/GenericVideoReceiver.java Tools/jpeg_receiver/DiscoveryProbe.java
"$jdk/bin/java" -cp "$work:$cp" DiscoveryProbe "${1:?host required}" "${2:-13579}"
