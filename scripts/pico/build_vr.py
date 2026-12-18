"""Reproduce the tested 1.3.1-multicamera VR APK from a pinned Android build."""

import hashlib
import io
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
RELEASE = ROOT / "Builds/VR-1.3.1-4"
SOURCE = RELEASE / "XRoboToolkit-Multicamera.apk"
OUTPUT = RELEASE / "XRoboToolkit-VR-AB.apk"
SOURCE_SHA256 = "919646032f266af903dcd55c38163712f96dbaf909a8b434b25cf01c6d812848"
OUTPUT_SHA256 = "8965baf728a4916fee10d5981cd8f591dbe8249f6fe08abd789eec9d166f9c4e"
EDITOR = Path(os.environ.get("UNITY_EDITOR", Path.home() / ".local/share/rpd-unity/editor/Editor/Unity"))
ANDROID = EDITOR.parent / "Data/PlaybackEngines/AndroidPlayer"
TOOLS = ANDROID / "SDK/build-tools/32.0.0"


def check_digest(data, expected, name):
    actual = hashlib.sha256(data).hexdigest()
    if actual != expected:
        raise SystemExit(f"Unexpected SHA-256 for {name}: {actual}")


def replace_once(data, old, new):
    if len(old) != len(new) or data.count(old) != 1:
        raise SystemExit("Unexpected APK resource layout")
    return data.replace(old, new)


def vr_resource(name, data):
    if name not in ("AndroidManifest.xml", "resources.arsc"):
        return data
    data = replace_once(data, "com.xrobotoolkit.client.genericvideo".encode("utf-16le"),
                        "com.xrobotoolkit.client.g122vrtest01".encode("utf-16le"))
    if name == "resources.arsc":
        return replace_once(data, b"XRoboToolkit Video", b"XRoboToolkit VR AB")

    # In this exact binary XML, enable_mr_safeguard has a typed integer
    # value at byte 7552. Both the input and signed output are hash locked.
    offset = 7552
    if data[offset - 4:offset + 4] != bytes.fromhex("08000010 01000000"):
        raise SystemExit("Unexpected enable_mr_safeguard value")
    return data[:offset] + b"\x00" + data[offset + 1:]


def main():
    source = SOURCE.read_bytes()
    check_digest(source, SOURCE_SHA256, SOURCE)
    if OUTPUT.exists():
        check_digest(OUTPUT.read_bytes(), OUTPUT_SHA256, OUTPUT)

    env = dict(os.environ, JAVA_HOME=str(ANDROID / "OpenJDK"))
    env.setdefault("XRBT_DEBUG_STORE_PASS", "android")

    def run(tool, *args):
        subprocess.run([TOOLS / tool, *args], env=env, check=True)

    with TemporaryDirectory(dir=RELEASE) as tmp:
        raw, aligned, signed = (Path(tmp) / n for n in ("raw.apk", "aligned.apk", "signed.apk"))
        with ZipFile(io.BytesIO(source)) as original, ZipFile(raw, "w") as result:
            for entry in original.infolist():
                result.writestr(entry, vr_resource(entry.filename, original.read(entry)))
        run("zipalign", "-p", "4", raw, aligned)
        run("apksigner", "sign", "--ks", Path.home() / ".android/debug.keystore",
            "--ks-key-alias", "androiddebugkey", "--ks-pass", "env:XRBT_DEBUG_STORE_PASS",
            "--v1-signing-enabled", "false", "--v2-signing-enabled", "true",
            "--v3-signing-enabled", "true", "--v4-signing-enabled", "false",
            "--out", signed, aligned)
        run("zipalign", "-c", "-p", "4", signed)
        run("apksigner", "verify", "--print-certs", signed)
        check_digest(signed.read_bytes(), OUTPUT_SHA256, signed)
        if not OUTPUT.exists():
            signed.rename(OUTPUT)
    print(OUTPUT_SHA256, OUTPUT)


if __name__ == "__main__":
    main()
