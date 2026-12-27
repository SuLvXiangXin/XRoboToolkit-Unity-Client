# 独立 JPEG 相机预览

[English](generic-video.md)

在 **XRoboToolkit Video** 中连接 PC Service，确认状态为 WORKING，然后选择
**GENERIC → Preview**。视频使用当前 XR 主机的 TCP 13579，面板底部显示实际地址。
首次打开时显示默认相机。

![布局工具栏，当前选中单画面](pico-layouts.png)

布局图标从左到右依次为单画面、画中画、双画中画、双画面、一主两副和四宫格。绿色标记表示当前布局。

点击窗口上方的 Topic 打开分页选择菜单。副窗点「Set Main」可与主画面互换。
「Clear」只清除所选窗口。「X」停止所有预览流并保留布局与选择，下次连接同一主机和端口时恢复。

按住扳机拖动左上角移动面板，拖动右下角缩放。射线移出窗口后仍可继续拖动，松开扳机结束。「Reset」恢复尺寸和位置。打开选择菜单时刷新列表，
也可点「Refresh」。后台每 10 秒查询一次。已选话题失联时保留选择并等待恢复。
同一时间只运行一个姿态客户端。

## 数据链路

```text
相机原生 MJPEG → 已有 ROS CompressedImage topic → 原样 JPEG 字节
  → TCP → PICO 后台 BitmapFactory 解码 → 裁剪后的 Surface → Unity 纹理
```

同一通道在多个窗口共用连接和纹理。最后一个使用它的窗口隐藏或清空后停止接收和解码。
发送端保留已配置通道的帧率和裁剪参数，自动发现的图像话题需发布完整 JPEG。
GENERIC 使用 JPEG 路径，旧 H.264 发送端不兼容；原有其他 XRoboToolkit 相机模式与 GENERIC 独立。

PICO 网络接收和 JPEG 解码使用独立后台线程，只保留最新的待解码 JPEG。复用 Bitmap
避免每帧分配像素内存，最多一帧 Surface 等待 Unity 消费。Unity 每次 Update 最多
更新一次新画面，JPEG 字节与像素数组不会经 JNI 传入 C#。FBO 桥接使用项目现有
OpenGLES3、单图形线程配置。断网自动重连，接收端超过 500 ms 的帧会被丢弃或隐藏。
帧龄从完整包接收完成开始计算，**不是从相机曝光开始，不代表端到端延迟**。

## v2 协议

发送端默认 TCP **13579**。包格式为 `type:u8 | length:u32 大端 | payload`，
CONFIG=1、VIDEO=2、STATUS=3。STATUS 最大 16 KiB，CONFIG 最大 1 MiB，VIDEO 最大 16 MiB。
仅用于可信局域网或 USB。

1. PICO 用独立连接发送 `{"protocol":2,"codec":"jpeg","list_cameras":true,"include_topics":true}`。
   CONFIG 中的 `available_cameras` 和 `topics` 按位置对应，`default_camera` 指定默认通道。旧版发送端省略话题时按 ID 选源。
   用户选中某一路后建立新连接，发送 `{"protocol":2,"codec":"jpeg","camera_id":"front","fps":60}`。
   发送端按通道限帧，切换上游话题只触发该路重新握手。
2. 发送端返回 CONFIG，例如：

```json
{"protocol":2,"session":"unique-id","codec":"jpeg","camera_id":"head_rgb","available_cameras":["head_rgb","left_wrist_rgb","right_wrist_rgb"],"layout":"side_by_side","view":"left_half","width":1856,"height":800,"fps":30,"source":"/camera/head_rgb/image_raw/compressed"}
```

3. PICO 核对返回的相机 ID，准备独立显示 Surface，返回 STATUS
   `{"session":"unique-id","ready":true}`。
4. 每个 VIDEO payload 是一张**原始完整 JPEG**，没有额外逐帧头。分辨率或布局变化
   需要新会话。PICO 定期发送 STATUS：`session`、`received`、`decoded`、`displayed`、
   `dropped`、`display_age_ms`、`unity_hz`、`unity_max_frame_ms`。

网络 CONFIG 的尺寸为原始 JPEG 完整尺寸；Java 给 Unity 的格式报告裁剪后的显示
尺寸，窗口缩放和宽高比控制沿用原逻辑。发送端遇到背压应断开，不能积压旧图像。
JPEG 比 H.264 占用更多 Wi-Fi 带宽，部署时需测量实际 JPEG 码率、发送端总 CPU
以及接收显示新鲜度。

## 构建与安装

使用已激活的 **Unity 2022.3.16f1** 与 Android Build Support：

```sh
/absolute/path/to/Unity -batchmode -nographics -quit -buildTarget Android \
  -projectPath /absolute/path/to/XRoboToolkit-Unity-Client \
  -executeMethod GenericVideoBuilder.BuildBatch -logFile /absolute/path/to/build.log
adb install -r Builds/XRoboToolkit-GenericVideo.apk
```

`XRBT_VIDEO_APK` 可覆盖输出路径。构建采用 ARM64/IL2CPP、target API 31 和本地 debug
签名。包名 `com.xrobotoolkit.client.genericvideo`，名称 **XRoboToolkit Video**，
版本 **1.5.2-preview**，versionCode **9**。与原来的 `com.xrobotoolkit.client` 并存，设置独立。

仅修改 Java 接收器时，可用 `scripts/pico/build_jpeg_android.sh` 从已有 Unity Android
导出工程重建。它复用已经编译的 Unity 资源与原生库，**不会编译 C# 或场景**。
全新克隆或修改了资源、场景、依赖、插件时使用 Unity 构建。
保留原 1.3.1 Android 导出工程的构建机可执行 `python3 scripts/pico/build_dynamic_export.py`。
脚本在临时目录重编 C#、IL2CPP、ARM64 原生库和 Java，复用导出资源，检查签名与对齐，
生成 `Builds/Dynamic-1.5.2-9/Sim2Real-PICO-1.5.2-9.apk`。

所有视频源可用时，运行 `Tools/jpeg_receiver/run_discovery_probe.sh HOST 13579`，
使用桌面 JVM 执行客户端通道发现，逐路核对握手和三帧 JPEG。头显渲染需单独验证。

## XR 主机

GENERIC 必须先连接 PC Service，并且始终使用当前 XR 连接的主机 IP。
姿态使用 TCP 63901，JPEG 视频使用独立的 TCP 13579 多连接。
旧的 `generic_video.json` 文件不再参与 GENERIC 视频连接。

Logcat 的 `GENERIC_VIDEO` 行报告状态、显示帧数和 Unity 帧间隔。部署验证应覆盖
方向、裁剪、关闭/重开、断流恢复、源尺寸切换，再比较视频开关前后的姿态间隔和 CPU。

### 设备端接收器验证

`Tools/jpeg_receiver/run_probe.sh SERIAL HOST PORT SECONDS [left_half|right_half|full]`
在 Android GLES 测试进程中加载**已安装 APK 的接收器类**，检查解码显示和正常停止，
不发送姿态或电机命令。可选 view 参数对四象限颜色测试图作像素断言，只用于
`Tools/jpeg_receiver/pattern_sender.py`（需 Pillow）。PC 启动测试图发送器后，依次运行
左半、右半、全幅探针。验证重连时，发送器加 `--frames 90`，运行一个 15 秒探针，
不加 view 断言，应出现三次格式代次。该测试验证 Android 接收器与纹理桥接，Unity
界面仍需在 APP 中检查。

`Tools/jpeg_receiver/run_multicamera_probe.sh SERIAL HOST 13579` 对真实发送端验证三路
独立纹理、三路→头部→左腕→右腕→三路重连，以及帧新鲜度。
使用 Sim2Real 的 RGB 测试源（`src/hardware/pico/video_sender/test/multicamera_fixture.py`）时可添加
`fixture` 参数。测试发送端需在同一独立 ROS 域内使用独立端口，并在 YAML 中将三路通道均设为
`layout: mono` 和 `view: full`。
这时额外断言三路红绿蓝像素以排除纹理串路。探针不发送姿态或电机命令，
不能代替 Unity 界面的射线交互验收。
