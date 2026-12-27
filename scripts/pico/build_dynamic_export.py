"""Build the dynamic viewer from the archived Unity Android export, without changing its files.

Requires the original player build graph and its local ARM64 toolchain. For other
exports or changes to scenes, package dependencies or plugins use BuildBatch.
"""
import concurrent.futures
import hashlib
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import tempfile
import uuid
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
BEE = ROOT / "Library/Bee"
ART = BEE / "artifacts/Android"
PLAYER = BEE / "Player1198746c.dag.json"
GRAPH_HASH = "a9ad528573fcb40c16a32b877529618a7c602758d519839bbe3888506d32ef3c"


def commands(nodes, prefix):
    return [shlex.split(n["Action"]) for n in nodes
            if n["Annotation"].startswith(prefix) and n.get("Action")]


def compile_player(work, nodes):
    dag = json.loads((BEE / "1300b0aP.dag.json").read_text())["Nodes"]
    csc, = [cmd for cmd in commands(dag, "Csc ") if cmd[-2].endswith("/Assembly-CSharp.rsp")]
    data = Path(csc[0]).parents[1]
    mono = data / "MonoBleedingEdge/lib/mono/unityaot-linux"
    original = Path(csc[-2][1:]).read_text().splitlines()
    # Match the exported runtime assemblies. The original reference assemblies
    # supply compile-time constants omitted from the stripped player.
    refs = {p.name: p for p in (ART / "ManagedStripped").glob("*.dll")}
    del refs["Assembly-CSharp.dll"]
    refs["mscorlib.dll"] = mono / "mscorlib.dll"
    refs["netstandard.dll"] = mono / "Facades/netstandard.dll"
    refs["PICO.TobSupport.dll"] = BEE / "artifacts/1300b0aP.dag/PICO.TobSupport.ref.dll"
    refs["UnityEngine.AndroidJNIModule.dll"] = (data / "PlaybackEngines/AndroidPlayer"
                                               / "Variations/il2cpp/Managed/UnityEngine.AndroidJNIModule.dll")
    args = [line for line in original if not line.startswith(("-r:", "-out:", "-refout:"))]
    args += [f'-r:"{p}"' for p in refs.values()]
    args += [f'-out:"{work}/Assembly-CSharp.dll"', f'-refout:"{work}/Assembly-CSharp.ref.dll"']
    response = work / "player.rsp"
    response.write_text("\n".join(args) + "\n")
    subprocess.run([*csc[:-2], "@" + str(response), csc[-1]], check=True)
    managed = work / "managed"
    shutil.copytree(ART / "ManagedStripped", managed)
    for ext in ("dll", "pdb"):
        shutil.copy2(work / ("Assembly-CSharp." + ext), managed)
    convert, = [shlex.split(n["Action"]) for n in nodes if "--convert-to-cpp" in (n.get("Action") or "")]
    subprocess.run([arg.replace(str(ART / "il2cppOutput"), str(work / "il2cppOutput"))
                    .replace("Library/Bee/artifacts/Android/ManagedStripped", str(managed))
                    for arg in convert if not arg.startswith(("--profiler", "--enable-analytics", "--print-command-line"))],
                   check=True)
    return data / "PlaybackEngines/AndroidPlayer"


def native(work, nodes):
    old = ART / "il2cppOutput/cpp"
    new = work / "il2cppOutput/cpp"
    link, = commands(nodes, "Link_Android_arm64 ")
    recipes = {Path(a[-1]).name: a for a in commands(nodes, "C_Android_arm64 ") if Path(a[-1]).parent == old}
    inputs = sorted(p for p in new.iterdir() if p.suffix in (".cpp", ".c"))
    if set(recipes) - {p.name for p in inputs}:
        raise RuntimeError("incompatible generated compilation units")

    def build(path):
        cmd = recipes.get(path.name, recipes["Assembly-CSharp.cpp"]).copy()
        prior = cmd[cmd.index("-o") + 1]
        if path.name in recipes and (old / path.name).read_bytes() == path.read_bytes() and Path(prior).is_file():
            return prior, prior
        if path.name not in recipes and not path.name.startswith("Assembly-CSharp__"):
            raise RuntimeError("unexpected native source " + path.name)
        dest = str(work / (path.name + ".o"))
        cmd = [a.replace(str(old), str(new)) for a in cmd]
        cmd[-1] = str(path)
        cmd[cmd.index("-o") + 1] = dest
        subprocess.run(cmd, check=True)
        return prior if path.name in recipes else None, dest

    with concurrent.futures.ThreadPoolExecutor(max_workers=12) as pool:
        for prior, dest in pool.map(build, inputs):
            if prior:
                link[link.index(prior)] = dest
            else:
                link.insert(link.index("-o"), dest)
    dbg = work / "libil2cpp.dbg.so"
    link[link.index("-o") + 1] = str(dbg)
    subprocess.run(link, check=True)
    subprocess.run([Path(link[0]).with_name("llvm-objcopy"), "--strip-all-gnu", dbg, work / "libil2cpp.so"],
                   check=True)


def package(work, android):
    project = work / "gradle"
    shutil.copytree(BEE / "Android/Prj/IL2CPP/Gradle", project,
                    ignore=shutil.ignore_patterns(".gradle", "build", ".cxx"))
    launcher = project / "launcher/build.gradle"
    text = launcher.read_text()
    if "versionCode 4" not in text or "versionName '1.3.1-multicamera'" not in text:
        raise RuntimeError("expected the archived 1.3.1 export")
    launcher.write_text(text.replace("versionCode 4", "versionCode 9")
                       .replace("versionName '1.3.1-multicamera'", "versionName '1.5.2-preview'"))
    main = project / "unityLibrary/src/main"
    # Unity compares this asset with files/il2cpp/unity.ver on Android.
    # Reusing the export GUID keeps the previous player's metadata after adb install -r.
    guid = str(uuid.uuid4())
    (main / "assets/bin/Data/unity_app_guid").write_text(guid)
    lib = "lib/arm64-v8a/libil2cpp.so"
    shutil.copy2(work / "libil2cpp.so", main / "jniLibs/arm64-v8a/libil2cpp.so")
    shutil.copytree(work / "il2cppOutput/data", main / "assets/bin/Data/Managed", dirs_exist_ok=True)
    apk = work / "Sim2Real-PICO-1.5.2-9.apk"
    env = dict(os.environ, UNITY_ANDROID_EXPORT=str(project), XRBT_VIDEO_APK=str(apk),
               JAVA_HOME=str(android / "OpenJDK"))
    subprocess.run(["bash", "scripts/pico/build_jpeg_android.sh"], env=env, check=True)
    tools = android / "SDK/build-tools/32.0.0"
    subprocess.run([tools / "apksigner", "verify", "--verbose", apk], env=env, check=True)
    subprocess.run([tools / "zipalign", "-c", "-p", "4", apk], check=True)
    with ZipFile(apk) as archive:
        meta = archive.read("assets/bin/Data/Managed/Metadata/global-metadata.dat")
        if (archive.read("assets/bin/Data/unity_app_guid") != guid.encode() or
                archive.testzip() or archive.read(lib) != (work / "libil2cpp.so").read_bytes() or
                meta != (work / "il2cppOutput/data/Metadata/global-metadata.dat").read_bytes() or
                b"available_cameras" not in meta or b"GenericVideoReceiver$Discovery" not in meta):
            raise RuntimeError("APK does not contain the requested player")
    target = ROOT / "Builds/Dynamic-1.5.2-9" / apk.name
    target.parent.mkdir(exist_ok=True, parents=True)
    shutil.copy2(apk, target)
    print(hashlib.sha256(target.read_bytes()).hexdigest(), target)


if __name__ == "__main__":
    os.chdir(ROOT)
    if hashlib.sha256(PLAYER.read_bytes()).hexdigest() != GRAPH_HASH:
        raise SystemExit("Expected the archived Android player graph. Use Unity BuildBatch for a fresh checkout.")
    graph = json.loads(PLAYER.read_text())["Nodes"]
    (ROOT / "out").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "out", prefix="dynamic-build-") as tmp:
        workdir = Path(tmp)
        toolchain = compile_player(workdir, graph)
        native(workdir, graph)
        package(workdir, toolchain)
