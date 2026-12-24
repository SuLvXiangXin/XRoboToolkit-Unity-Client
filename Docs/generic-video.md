# Independent JPEG camera preview

[中文](generic-video_zh.md)

Connect PC Service, then select **GENERIC** and click **打开视频** (Open video).
Playback connects immediately to the active XR host on TCP port 13579; there is
no separate video IP selection. The window shows the connected IP and port.
The viewer requests the channel catalog and opens the server's default channel.
The toolbar shows four IDs per page. Select any combination across pages. Select an
active ID again or press **×** to close it. The toolbar stays available when the
last window closes. **刷新** refreshes the catalog. A background refresh runs every
15 seconds and preserves open windows for retained IDs. **关闭视频** ends playback.
Tracking and ROS camera publication remain independent. Run only one tracking
client at a time. The window follows the head; drag its title bar to move it and
its lower-right corner to resize. Position and size are saved separately for
each camera, grid size and slot.

## Data path

```text
Camera-native MJPEG → existing ROS CompressedImage topic → unchanged JPEG bytes
  → TCP → PICO background BitmapFactory decode → cropped Surface → Unity texture
```

Each camera has its own connection. The server selects the ROS compressed JPEG
topic, frame rate and optional resizing per ID. Closing a window stops its decoder
and releases demand for that stream. Full side-by-side images cross the network; PICO selects
the left or right half when drawing to its Surface. Mono/full-frame also works.
This replaces the GENERIC mode's H.264 v1 path; older H.264 senders are incompatible.
Other original XRoboToolkit camera modes are independent of GENERIC.

PICO network and JPEG decoding use separate background threads. Only the newest
pending JPEG is retained. A reusable Bitmap avoids allocating pixels each frame;
one Surface frame can wait for Unity. Unity only blits a newly decoded frame,
at most once per Update. No JPEG bytes or pixel arrays cross JNI into C#.
Use the project's OpenGLES3 / single graphics thread settings for the FBO bridge.
Network loss reconnects automatically. Frames older than 500 ms at the receiver
are discarded/hidden. Receiver age starts at complete packet reception, **not**
camera exposure, and is not an end-to-end latency measurement.

## Protocol v2

Default sender TCP port: **13579**. Every packet is `type:u8 | length:u32 big-endian |
payload`; CONFIG=1, VIDEO=2, STATUS=3. STATUS is limited to 16 KiB, CONFIG to 1 MiB and a VIDEO
packet at most 16 MiB. The connection is for trusted LAN/USB use.

1. A short-lived STATUS request `{"protocol":2,"codec":"jpeg","list_cameras":true}`
   returns a CONFIG with `available_cameras` and `default_camera`. This requires no
   active publishers. Older v2 senders may send a normal CONFIG on this connection.
   For each selected ID the client opens a new connection and sends
   `{"protocol":2,"codec":"jpeg","camera_id":"front","fps":60}`. The server caps FPS.
   The returned ID must match. Switching the upstream topic reconnects only that ID.
2. Sender sends CONFIG, for example:

```json
{"protocol":2,"session":"unique-id","codec":"jpeg","camera_id":"head_rgb","available_cameras":["head_rgb","left_wrist_rgb","right_wrist_rgb"],"layout":"side_by_side","view":"left_half","width":1856,"height":800,"fps":30,"source":"/camera/head_rgb/image_raw/compressed"}
```

3. PICO verifies the returned camera ID, prepares its own display Surface and sends
   STATUS `{"session":"unique-id","ready":true}`. Wrist cameras use `mono` / `full`.
4. Each VIDEO payload is one complete **original JPEG**, without extra per-frame
   headers. Resolution/layout changes require a new session. PICO periodically
   reports `session`, `received`, `decoded`, `displayed`, `dropped`, `display_age_ms`,
   `unity_hz`, and `unity_max_frame_ms` in STATUS.

The wire dimensions describe the full source JPEG. The Java-to-Unity format
reports the displayed crop dimensions, so existing window and aspect controls
remain unchanged. Sender backpressure must disconnect rather than accumulate
old images. Compared with H.264 this uses more Wi-Fi bandwidth; measure the actual
JPEG size/rate, total sender CPU and receiver freshness on the deployment network.

## Build and install

Use Unity **2022.3.16f1** with an active license and Android Build Support:

```sh
/absolute/path/to/Unity -batchmode -nographics -quit -buildTarget Android \
  -projectPath /absolute/path/to/XRoboToolkit-Unity-Client \
  -executeMethod GenericVideoBuilder.BuildBatch -logFile /absolute/path/to/build.log
adb install -r Builds/XRoboToolkit-GenericVideo.apk
```

`XRBT_VIDEO_APK` overrides the output path. Builds use ARM64/IL2CPP, target API 31
and the local debug keystore. Package: `com.xrobotoolkit.client.genericvideo`,
label: **XRoboToolkit Video**, version: **1.4.0-dynamic**, versionCode: **6**.
It is installed alongside the original `com.xrobotoolkit.client` with independent settings.

For the archived 1.3.1 player export only, run `python3 scripts/pico/build_dynamic_export.py`.
It recompiles C#, IL2CPP, ARM64 native code and Java in a temporary directory, reuses
the exported scenes and dependencies, and verifies signing and alignment.
The output is `Builds/Dynamic-1.4.0-6/Sim2Real-PICO-1.4.0-6.apk`. Use Unity for
fresh checkouts or asset, scene, dependency and plugin changes. The Java-only
script does not update C# code.

`Tools/jpeg_receiver/run_discovery_probe.sh HOST 13579` uses a desktop JVM to run
the actual discovery client and check three JPEG packets per channel. Run it
when all configured sources are available. Test headset rendering separately.

## XR host

GENERIC requires an active PC Service connection and always uses that connection's
host. XR tracking uses TCP 63901; JPEG video uses independent TCP connections
on 13579. The old `generic_video.json` file is ignored for GENERIC playback.

Logcat `GENERIC_VIDEO` lines report state, displayed frames and Unity intervals.
Verify image orientation/crop, close/reopen, disconnect/recovery and source format
changes, then compare tracking intervals and CPU with video off/on.

### On-device receiver checks

`Tools/jpeg_receiver/run_probe.sh SERIAL HOST PORT SECONDS [left_half|right_half|full]`
loads the **installed APK's receiver class** in an Android GLES test process. It
checks decoded/displayed frames and stop completion without sending pose/motor
commands. The optional view argument asserts the pixels of the color-quadrant
fixture (use it only with `Tools/jpeg_receiver/pattern_sender.py`, which requires
Pillow). Start that fixture on the PC and run one probe per view in order. For
reconnect coverage, use fixture `--frames 90` and one 15-second probe without a
view assertion: all three format generations should appear. This checks the
Android receiver/texture bridge; the Unity UI must also be checked in the app.

`Tools/jpeg_receiver/run_multicamera_probe.sh SERIAL HOST 13579` checks concurrent
independent textures, all → head → left → right → all/reconnect, and frame freshness
against the real sender. Add `fixture` only with the LogosCpp isolated RGB fixture
(`src/video_sender/test/multicamera_fixture.py`) and a matching sender using that
ROS domain, alternate ports, and `--layout mono --view full`. It then also asserts
red/green/blue pixels per camera to detect texture cross-talk. This probe does not
send pose or motor commands and does not validate Unity's UI ray interaction.
