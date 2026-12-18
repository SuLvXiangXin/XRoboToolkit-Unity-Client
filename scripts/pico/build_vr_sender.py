"""Rebuild the sender from the 1.3.1 Android IL2CPP export with its original NDK."""
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
os.chdir(ROOT)
BASE = ROOT / 'Builds/VR-1.3.1-4/XRoboToolkit-VR-AB.apk'
BEE = ROOT / 'Library/Bee'
SOURCE = BEE / 'artifacts/Android/il2cppOutput/cpp/Assembly-CSharp__2.cpp'
EDITOR = Path(os.environ.get('UNITY_EDITOR', Path.home() / '.local/share/rpd-unity/editor/Editor/Unity'))
ANDROID = EDITOR.parent / 'Data/PlaybackEngines/AndroidPlayer'
TOOLS = ANDROID / 'SDK/build-tools/32.0.0'
LIB = 'lib/arm64-v8a/libil2cpp.so'
MANIFEST = 'AndroidManifest.xml'


def require(condition, description):
    if not condition:
        raise SystemExit(description)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def once(data, key, value):
    require(data.count(key) == 1, f'Expected a single match for {key!r}')
    return data.replace(key, value)


def optimize(code):
    # Only change the producer calls and the sender loop. Do not wait inside
    # the C# socket monitor. A pending signal covers an enqueue racing wait.
    gate = r'''
#include <condition_variable>
#include <chrono>
#include <mutex>
namespace {
struct XrSenderGate {
    std::mutex mutex;
    std::condition_variable event;
    bool pending = false;
    void signal() {
        {
            std::lock_guard<std::mutex> guard(mutex);
            pending = true;
        }
        event.notify_one();
    }
    void wait() {
        std::unique_lock<std::mutex> guard(mutex);
        event.wait_for(guard, std::chrono::milliseconds(100), [this] { return pending; });
        pending = false;
    }
};
XrSenderGate xrSender;
std::mutex xrCommandQueue;
}
'''
    code = once(code, '#include <limits>', '#include <limits>\n' + gate)
    def edit(name, fn):
        nonlocal code
        start = code.rindex('IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR void TcpHandler_' + name + '_m')
        end = code.index('\n}', start)
        code = code[:start] + fn(code[start:end]) + code[end:]

    def enqueue(body):
        match = re.search(r'^\s*((?:Concurrent)?Queue_1_Enqueue_m\w+\(.*;)$', body, re.M)
        line = match[1]
        locked = line if line.startswith('Concurrent') else (
            '{ std::lock_guard<std::mutex> guard(xrCommandQueue); ' + line + ' }')
        return once(body, line, locked + '\n\t\txrSender.signal();')

    def sender(body):
        body = once(body, '\n{\n', '\n{\n\tbool idle = false;\n')
        body = once(body, 'IL_001a:\n\t{\n\t}', '''IL_001a:
    {
        if (idle) {
            xrSender.wait();
            if (__this->____state != 3) goto IL_0253;
        }
        idle = false;
    }''')
        # There is one command consumer. Protect the plain Queue on both sides.
        for part in ('L_9 = Queue_1_Dequeue_', 'L_38 = Queue_1_get_Count_'):
            line = next(s.strip() for s in body.splitlines() if part in s)
            body = once(body, line, '{ std::lock_guard<std::mutex> guard(xrCommandQueue); ' + line + ' }')
        body = once(body, 'if ((((int32_t)L_42) <= ((int32_t)0)))',
                    'idle = (L_42 <= 0);\n\t\t\t\t\tif (idle)')
        line = next(s.strip() for s in body.splitlines() if 'Thread_Sleep_' in s and '((int32_t)14)' in s)
        return once(body, line, 'idle = true;')

    for method in ('Send', 'SendCustomData', 'Update'):
        edit(method, enqueue)
    edit('OnSendThread', sender)
    edit('OnDestroy', lambda b: once(b, '__this->____state = 6;', '__this->____state = 6;\n\t\txrSender.signal();'))
    return code


def native(code, work):
    dag = BEE / 'Player1198746c.dag.json'
    require(digest(dag) == 'a9ad528573fcb40c16a32b877529618a7c602758d519839bbe3888506d32ef3c',
            'Wrong Android build graph')
    nodes = json.loads(dag.read_text())['Nodes']
    def command(name):
        matches = [shlex.split(n['Action']) for n in nodes if n['Annotation'].startswith(name)
                   and n.get('Action') and (name.startswith('Link_') or str(SOURCE) in n['Action'])]
        require(len(matches) == 1, 'Expected the pinned ARM64 export')
        args = matches[0]
        require(Path(args[0]).resolve() == (ANDROID / 'NDK/toolchains/llvm/prebuilt/linux-x86_64/bin/clang++').resolve(),
                'Expected original Android clang++')
        return args

    compile_args = command('C_Android_arm64 ')
    link_args = command('Link_Android_arm64 ')
    original = compile_args[compile_args.index('-o')+1]
    src = work / SOURCE.name
    src.write_text(code)
    obj = work / 'sender.o'
    compile_args[compile_args.index(str(SOURCE))] = src
    compile_args[compile_args.index(original)] = obj
    link_args[link_args.index(original)] = obj
    dbg = work / 'libil2cpp.dbg.so'
    link_args[link_args.index('-o')+1] = dbg
    result = work / 'libil2cpp.so'
    subprocess.run(compile_args, check=True)
    subprocess.run(link_args, check=True)
    subprocess.run([Path(compile_args[0]).with_name('llvm-objcopy'), '--strip-all-gnu', dbg, result], check=True)
    return result


def manifest(data):
    # Only the exact pinned APK has this layout. Bump Android versionCode and versionName.
    data = once(data, bytes.fromhex('08000010 04000000'), bytes.fromhex('08000010 05000000'))
    return once(data, '1.3.1-multicamera'.encode('utf-16le'), '1.3.2-multicamera'.encode('utf-16le'))


def build(work, transform=optimize, resources=None):
    require(digest(BASE) == '8965baf728a4916fee10d5981cd8f591dbe8249f6fe08abd789eec9d166f9c4e', 'Wrong base APK')
    require(digest(SOURCE) == '166f247543c355003d92cc7a4660c2139e25b2286ae74d5fdec89fc622196e00', 'Wrong generated sender')
    work.mkdir(exist_ok=True, parents=True)
    lib = native(transform(SOURCE.read_text()), work)
    raw, aligned, signed = [work / n for n in ('raw.apk', 'aligned.apk', 'XRoboToolkit-VR-AB.apk')]
    with ZipFile(BASE) as src, ZipFile(raw, 'w') as out:
        for entry in src.infolist():
            name = entry.filename
            data = src.read(entry)
            if name == LIB:
                data = lib.read_bytes()
            elif name == MANIFEST:
                data = manifest(data)
            if resources:
                data = resources(name, data)
            out.writestr(entry, data)

    env = dict(os.environ, JAVA_HOME=str(ANDROID / 'OpenJDK'))
    env.setdefault('XRBT_DEBUG_STORE_PASS', 'android')
    def run(tool, *args):
        subprocess.run([TOOLS / tool, *args], env=env, check=True)
    run('zipalign', '-f', '-p', '4', raw, aligned)
    run('apksigner', 'sign', '--ks', Path.home() / '.android/debug.keystore',
        '--ks-key-alias', 'androiddebugkey', '--ks-pass', 'env:XRBT_DEBUG_STORE_PASS',
        '--v1-signing-enabled', 'false', '--v2-signing-enabled', 'true',
        '--v3-signing-enabled', 'true', '--v4-signing-enabled', 'false',
        '--out', signed, aligned)
    run('zipalign', '-c', '-p', '4', signed)
    run('apksigner', 'verify', '--print-certs', signed)
    with ZipFile(BASE) as src, ZipFile(signed) as out:
        changed = {k for k in src.namelist() if src.read(k) != out.read(k)}
        require(src.namelist() == out.namelist(), 'Unexpected files')
        require(changed == ({LIB, MANIFEST, 'resources.arsc'} if resources else {LIB, MANIFEST}), str(changed))
    if not resources:
        require(digest(signed) == '29e9a5757009eee39e2e72cdd5587af48b0a1b5e100daa3e178054e39b3b6da9',
                'Output differs from the pinned VR release')
    print(digest(signed), signed)


if __name__ == '__main__':
    build(ROOT / 'Builds/VR-1.3.2-5')
