# PICO 4 Ultra 遥操作 VR 版

固定版本为 XRoboToolkit VR AB，包名 `com.xrobotoolkit.client.g122vrtest01`，
versionName 为 `1.3.1-multicamera`，versionCode 为 `4`。
同一个版本号也用于旧版，请按包名和 SHA-256 区分。
安装文件为 `Builds/VR-1.3.1-4/XRoboToolkit-VR-AB.apk`。

此版本复用已编译的多相机客户端，仅更改包名、显示名称和
`enable_mr_safeguard=0`。保留透视、身体和手部追踪、速度及加速度数据。
系统安全防护由头显设置管理。此版本仍使用原版发送线程。
不要将其他版本的 APK 用作输入。

## 复现

归档保存在构建机的 `Builds/VR-1.3.1-4/`，APK 和签名密钥均不纳入 Git。
从归档取出 `XRoboToolkit-Multicamera.apk` 放到该目录。
使用原 Android 调试签名密钥和 Unity 附带的 Android Build Tools 32.0.0。
脚本接受 `UNITY_EDITOR` 指定编辑器可执行文件的位置。
已验证环境为 Python 3.12.3、zlib 1.3 和 Unity 2022.3.16f1c1 的 Android 工具链。

```sh
python3 scripts/pico/build_vr.py
```

脚本检查输入和签名后的输出哈希、签名有效性与 APK 对齐。
二进制清单的修改位置只适用于此输入。升级需要重新核对元数据及产物。
本流程从已归档的 APK 复现，不编译 Unity 源码。

## 安装

在未进行遥操作时，选择目标设备的序列号后运行下列命令。
升级已有 VR 版时保留应用数据。

```sh
adb devices -l
adb -s "${ANDROID_SERIAL:?}" install --no-incremental --streaming -r Builds/VR-1.3.1-4/XRoboToolkit-VR-AB.apk
adb -s "$ANDROID_SERIAL" shell 'sha256sum "$(pm path com.xrobotoolkit.client.g122vrtest01 | cut -d: -f2)"'
```

安装文件的 SHA-256 为
`8965baf728a4916fee10d5981cd8f591dbe8249f6fe08abd789eec9d166f9c4e`。
