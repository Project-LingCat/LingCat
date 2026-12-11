# Android 协议原型

Android 应用在 `src/Client/Android`，通过 Gradle `includeBuild` 引用独立的 `LingCat.ClientProtocol.Java`。Java 库从共享的 `rpc_v1.proto` 运行 `protoc --java_out=lite`，生成文件留在 `build/`。可独立运行 `gradle -p src/Client/LingCat.ClientProtocol.Java test jar`。JAR 不包含 `.so`；需要运行 JNI 时，由应用打包与目标平台匹配的原生依赖。原型界面使用 Anvil，`LingCat.JavaNativeBridge` 用 `[UnmanagedCallersOnly]` 直接导出 JNI 函数。

## 构建和运行

从仓库根目录运行 `./src/Client/Android/build.sh`，一次完成 NativeAOT、AAR 和调试 APK 构建。只需要 AAR 时加 `--aar-only`。脚本从 `ANDROID_HOME`（或 `ANDROID_SDK_ROOT`）查找 SDK，默认使用其中的 NDK r26d。可用 `NDK` 指定 LLVM 工具链目录，用 `GRADLE` 指定 Gradle 可执行文件。脚本会打印 AAR 和 APK 的路径。

### 手动构建

从仓库根目录执行。需要 JDK 17（JDK 21 配合 Gradle 8.4 也已验证）、Gradle 8.4、`protoc`、Android SDK 34、Linux x64 的 Android NDK r26d，以及仓库指定的 .NET SDK。`ANDROID_HOME` 指向本机 Android SDK，`NDK` 指向 r26d 的 `toolchains/llvm/prebuilt/linux-x86_64`。

```sh
dotnet publish src/Client/LingCat.JavaNativeBridge -c Release -r android-arm64 \
  -p:PublishAot=true -p:PublishAotUsingRuntimePack=true \
  -p:CppCompilerAndLinker="$NDK/bin/clang" -p:ObjCopyName="$NDK/bin/llvm-objcopy" \
  -o "$PWD/artifacts/android-arm64"

NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
RUNTIME="$NUGET_PACKAGES/microsoft.netcore.app.runtime.nativeaot.android-arm64/10.0.15/runtimes/android-arm64/native"
gradle -p src/Client/Android :app:assembleDebug \
  -PlingcatNativeDir="$PWD/artifacts/android-arm64" \
  -PlingcatAndroidSodium="$NUGET_PACKAGES/libsodium/1.0.22/runtimes/android-arm64/native/libsodium.so" \
  -PlingcatAndroidCryptoJar="$RUNTIME/libSystem.Security.Cryptography.Native.Android.jar"
adb install -r src/Client/Android/app/build/outputs/apk/debug/app-debug.apk
```

Gradle 把 `lingcat_native.so` 打包为 `lib/arm64-v8a/liblingcat_native.so`，并放入 Android 版 `libsodium.so` 与匹配的运行时辅助 JAR。C# 的 `JNI_OnLoad` 将 JVM 交给 .NET Android 加密库初始化。NDK r20b 可以链接，但真机加载时缺少 ARM64 原子操作符号，因此使用 r26d。更换 linker 后，先清理对应 RID 的旧产物再发布。

### 交付预编译 AAR

发布方在生成原生库后运行下列命令（变量同上），即可把 Java 协议库、两份 Android ARM64 `.so` 和匹配的加密辅助 JAR 合成一个 AAR：

```sh
gradle -p src/Client/Android assembleLingCatProtocolAar \
  -PlingcatNativeDir="$PWD/artifacts/android-arm64" \
  -PlingcatAndroidSodium="$NUGET_PACKAGES/libsodium/1.0.22/runtimes/android-arm64/native/libsodium.so" \
  -PlingcatAndroidCryptoJar="$RUNTIME/libSystem.Security.Cryptography.Native.Android.jar"
```

产物为 `src/Client/Android/build/outputs/aar/lingcat-client-protocol-android-arm64.aar`。应用开发者可以直接引用它，无需重新编译原生库。以本仓库原型为例：

```sh
gradle -p src/Client/Android :app:assembleDebug \
  -PlingcatProtocolAar="$PWD/src/Client/Android/build/outputs/aar/lingcat-client-protocol-android-arm64.aar"
```

其他 Android 应用可通过 `implementation files('libs/lingcat-client-protocol-android-arm64.aar')` 引用，并显式声明 `implementation 'com.google.protobuf:protobuf-javalite:4.37.0'`，因为本地 AAR 文件不携带依赖元数据。普通 JVM 可直接使用 Java JAR 的消息类；若要调用 JNI 连接功能，需提供为该 JVM 所在系统和架构构建的 NativeAOT 库及 libsodium，Android AAR 的原生库不适用于桌面 JVM。

打开 **LingCat Prototype**，点击 **Test JNI and Protobuf Lite**；应显示 `JNI ABI 5 · Protobuf Lite → C# · libsodium OK`。输入可达的 LingCat 服务地址和由可信渠道取得的 Base64 公钥，点击 **Verify Noise handshake**。也可用 `adb reverse tcp:5204 tcp:5204` 连接电脑上的本地服务，手机端地址填 `http://127.0.0.1:5204/`，有部署前缀时可一并填写。握手探测不需要登录凭证。

## HTTP 会话接口

在后台线程调用 `openHttpSession(utf8Address, pinnedPublicKey)`。它执行服务发现并用固定公钥验证 Noise 握手，成功返回正数句柄；`-1` 表示参数无效，`-3` 表示无法建立连接。后续用 `sendHttpRequest(handle, request.toByteArray())` 发送 Protobuf Lite 的 `PackageRequest`，例如先登录再查询会话列表。请求 ID 由协议层生成。

响应通过 `PackageResponse.parseFrom(bytes)` 读取；业务错误仍是 `PackageResponse.error`。返回 `null` 表示无效句柄、请求无效或传输失败。传输失败时桥接层关闭该会话，客户端可用 `closeHttpSession(handle)` 统一清理，再建立新会话；该关闭操作可重复调用。正常结束也应在 `finally` 中关闭句柄。

握手探测还会发送一条未登录的 `GetMyChatsRequest`，确认能解码加密的 `Unauthenticated` 响应，并检查关闭后的句柄不可再用。

## 登录、列表和切换账号

填入服务器 URL、可信 Noise 公钥、用户 UUID 和登录 Key，点击 **Add and sign in**。登录成功后保存账号，并分页加载私聊、自聊和群聊。已保存的账号通过 **Switch** 切换；关闭旧会话并清空旧列表后才登录新账号。**Refresh chats** 会重新握手并读取列表，**Forget saved account** 删除本机保存的账号。登录 Key 使用 Android Keystore 的 AES-GCM 密钥加密，公钥固定校验仍在握手时执行。重开应用可以选回已保存的账号。

## WebSocket 会话接口（JNI ABI 5）

- `openWebSocketSession(address, pinnedPublicKey, login)` 接受 UTF-8 服务端地址、32 字节可信公钥和序列化后的 `UserLoginRequest`。成功返回正数句柄。`-3`（连接失败）和 `-4`（超时）可重试；`-1`（参数无效）、`-2`（固定公钥不匹配）、`-5`（登录验证失败）、`-6`（密码学验证失败）停止重试。
- `receiveEvent(handle)` 在独立后台线程等待事件。返回首字节 `1` 时，后续字节是 `PackageEvent`；否则返回单字节状态：`2` 对端关闭、`3` 传输错误、`4` 本地关闭或句柄不存在、`5` 已有读取者。
- `closeWebSocketSession(handle)` 可从另一个线程调用，结束阻塞的读取，可重复关闭。

登录后可先展示 HTTP 取得的会话列表。订阅成功后重新同步会话列表，发现未知会话的事件也会触发刷新。对端关闭或传输错误时，Java 管理器按 1、2、4、8、16、30 秒退避重连；切换账号会取消旧重连、关闭旧连接并丢弃旧通知。重连后尽量沿用已有 HTTP 会话，失效时才重新握手和登录，并按最后连续序号补拉当前聊天。

`lingcat.LingCatNativeBridge` 对应 JNI 符号；`lingcat.LingCatClientManager` 持有会话句柄，独立读取事件，并在串行会话工作线程通知调用方。原型界面继续放在 `io.github.moonleeeaf.lingcat.prototype`，使用 Anvil。正式 UI 计划迁到 `io.github.moonleeeaf.lingcat`，届时引入 Material Design Components `com.google.android.material:material:1.12.0` 重新设计。

业务请求沿用 v0.1 的 API 命名：`UserApi.login(client, …)`、`ChatApi.getMyChats(client)`、`ChatApi.getChatMessages(client, …)` 和 `ChatApi.sendChatMessage(client, …)`。这些 API 在串行会话工作线程调用，负责构造请求和校验响应。管理器负责通用 RPC 和会话恢复；只读请求在会话恢复后可重试一次，发送消息仍由调用方用原 `client_message_id` 重试。

## 文本聊天

点击任一会话可查看历史、加载下一页并发送文本。HTTP 发送回执和 WebSocket 推送会合并去重；若实时序号跳跃，客户端按最后连续序号补拉。断线后点击 **Reconnect and sync**，会重建会话并补齐当前聊天的历史。发送未确认时，可在当前聊天页点击 **Retry send**，沿用原 `client_message_id`。聊天页状态只保存在内存中；切换账号后重新加载。

## Android 版本兼容性

r26d 是构建工具版本，不等于最低 Android 版本。原型的 `minSdk` 为 24（Android 7.0），且只打包 `arm64-v8a`；本次两份 `.so` 的 ELF Android 标记均为 API 21。标记不是运行兼容性的证明：目前只在 Android 14 的 ARM64 设备上验证，发布前应测试最低目标版本，并验证 16 KB 页设备上的 APK 安装和原生库加载。
