# Android 协议原型

Android 应用在 `src/Client/LingCat.Client.Android`，通过 Gradle `includeBuild` 引用独立的 `LingCat.ClientProtocol.Java`。Java 库从共享的 `rpc_v1.proto` 运行 `protoc --java_out=lite`，生成文件留在 `build/`。可独立运行 `./src/Client/LingCat.Client.Android/gradlew -p src/Client/LingCat.ClientProtocol.Java test jar`。`LingCat.JavaNativeBridge` 用 `[UnmanagedCallersOnly]` 直接导出 JNI 函数。

## 构建和运行

用 Android Studio 打开 `src/Client/LingCat.Client.Android`，或在该目录的 `local.properties` 中设置 `sdk.dir`（填写 SDK 目录的绝对路径，不加引号）。构建会优先使用 `sdk.dir`，再尝试 `ANDROID_HOME` 或 `ANDROID_SDK_ROOT`。`local.properties` 和 `gradle.properties` 不加入版本控制；新克隆后需在项目根目录创建 `gradle.properties`，至少包含 `android.useAndroidX=true`，否则 Material Components 依赖会导致构建失败。

从源码构建需要 JDK 17 或 21、`protoc`、Android SDK 34、Linux x64 的 NDK r26d（`26.3.11579264`）以及仓库指定的 .NET SDK。项目沿用 v0.1 的 Gradle 8.4 wrapper 和 Android Gradle Plugin 8.3.0，从仓库根目录执行：

```sh
./src/Client/LingCat.Client.Android/gradlew -p src/Client/LingCat.Client.Android :app:assembleDebug
adb install -r src/Client/LingCat.Client.Android/app/build/outputs/apk/debug/app-debug.apk
```

`:app:assembleDebug` 会先执行 `publishLingCatNative` 和 `assembleLingCatProtocolAar`。NDK 不在 SDK 目录下时，用 `-PlingcatNdkToolchain=/绝对路径/toolchains/llvm/prebuilt/linux-x86_64` 指定 LLVM 工具链目录。Gradle 使用 NativeAOT 输出中的桥接库、Android 版 `libsodium.so` 和匹配的加密辅助 JAR。更换 linker 后，先清理对应 RID 的旧产物再发布。

### 交付预编译 AAR

只需要 AAR 时，执行：

```sh
./src/Client/LingCat.Client.Android/gradlew -p src/Client/LingCat.Client.Android assembleLingCatProtocolAar
```

默认产物为 `src/Client/LingCat.Client.Android/build/outputs/aar/lingcat-client-protocol-android-arm64-armv7-x86_64.aar`。可用 `-PlingcatAbis=x86_64` 等参数选择目标 ABI；AAR 名称会带上所选 ABI，排列与参数顺序无关。应用开发者可以直接引用它，无需重新编译原生库。以本仓库原型为例：

```sh
./src/Client/LingCat.Client.Android/gradlew -p src/Client/LingCat.Client.Android :app:assembleDebug \
  -PlingcatProtocolAar="$PWD/src/Client/LingCat.Client.Android/build/outputs/aar/lingcat-client-protocol-android-arm64-armv7-x86_64.aar"
```

其他 Android 应用可通过 `implementation files('libs/lingcat-client-protocol-android-arm64-armv7-x86_64.aar')` 引用，并显式声明 `implementation 'com.google.protobuf:protobuf-javalite:4.37.0'`，因为本地 AAR 文件不携带依赖元数据。普通 JVM 可直接使用 Java JAR 的消息类；若要调用 JNI 连接功能，需提供为该 JVM 所在系统和架构构建的 NativeAOT 库及 libsodium，Android AAR 的原生库不适用于桌面 JVM。

打开 **LingCat Prototype**，点击 **Test JNI and Protobuf Lite** 应显示 `JNI ABI 6 · Protobuf Lite → C# · libsodium OK`。也可用 `adb reverse tcp:5204 tcp:5204` 连接电脑上的本地服务，手机端地址填 `http://127.0.0.1:5204/`，有部署前缀时可一并填写。

## HTTP 会话接口

在后台线程调用 `openHttpSession(utf8Address, pinnedPublicKey)`。它执行服务发现并用固定公钥验证 Noise 握手，成功返回正数句柄；`-1` 表示参数无效，`-3` 表示无法建立连接。后续用 `sendHttpRequest(handle, request.toByteArray())` 发送 Protobuf Lite 的 `PackageRequest`，例如先登录再查询会话列表。请求 ID 由协议层生成。

响应通过 `PackageResponse.parseFrom(bytes)` 读取；业务错误仍是 `PackageResponse.error`。返回 `null` 表示无效句柄、请求无效或传输失败。传输失败时桥接层关闭该会话，客户端可用 `closeHttpSession(handle)` 统一清理，再建立新会话；该关闭操作可重复调用。正常结束也应在 `finally` 中关闭句柄。

## 登录、列表和切换账号

点击 **Add server and sign in**，输入根地址或部署子路径，核对发现的 SHA-256 公钥指纹，再输入用户 UUID 和登录 Key。Noise 握手成功后先保存固定公钥，再发送登录凭证；已保存的公钥不匹配时拒绝连接。应通过可信渠道核对指纹，单纯接受首次发现的公钥属于 TOFU。登录成功后保存账号并加载会话列表。**Switch** 切换账号，**Forget saved account** 移除本机保存的账号。登录 Key 使用 Android Keystore 的 AES-GCM 密钥加密保存。

## WebSocket 会话接口

- `openWebSocketSession(address, pinnedPublicKey, login)` 接受 UTF-8 服务端地址、32 字节可信公钥和序列化后的 `UserLoginRequest`。成功返回正数句柄。`-3`（连接失败）和 `-4`（超时）可重试；`-1`（参数无效）、`-2`（固定公钥不匹配）、`-5`（登录验证失败）、`-6`（密码学验证失败）停止重试。
- `receiveEvent(handle)` 在独立后台线程等待事件。返回首字节 `1` 时，后续字节是 `PackageEvent`；否则返回单字节状态：`2` 对端关闭、`3` 传输错误、`4` 本地关闭或句柄不存在、`5` 已有读取者。
- `closeWebSocketSession(handle)` 可从另一个线程调用，结束阻塞的读取，可重复关闭。

登录后可先展示 HTTP 取得的会话列表。订阅成功后重新同步会话列表，发现未知会话的事件也会触发刷新。对端关闭或传输错误时，Java 管理器按 1、2、4、8、16、30 秒退避重连；切换账号会取消旧重连、关闭旧连接并丢弃旧通知。重连后尽量沿用已有 HTTP 会话，失效时才重新握手和登录，并按最后连续序号补拉当前聊天。

`lingcat.LingCatNativeBridge` 对应 JNI 符号；`lingcat.LingCatClientManager` 持有会话句柄，独立读取事件，并在串行会话工作线程通知调用方。添加服务器与登录使用 Material Design Components `1.12.0`，会话列表和聊天仍使用 Anvil。正式应用包名迁移留待后续。

业务请求沿用 v0.1 的 API 命名：`UserApi.login(client, …)`、`ChatApi.getMyChats(client)`、`ChatApi.getChatMessages(client, …)` 和 `ChatApi.sendChatMessage(client, …)`。这些 API 在串行会话工作线程调用，负责构造请求和校验响应。管理器负责通用 RPC 和会话恢复；只读请求在会话恢复后可重试一次，发送消息仍由调用方用原 `client_message_id` 重试。

## 文本聊天

点击任一会话可查看历史、加载下一页并发送文本。HTTP 发送回执和 WebSocket 推送会合并去重；若实时序号跳跃，客户端按最后连续序号补拉。断线后点击 **Reconnect and sync**，会重建会话并补齐当前聊天的历史。发送未确认时，可在当前聊天页点击 **Retry send**，沿用原 `client_message_id`。聊天页状态只保存在内存中；切换账号后重新加载。

## Android 版本兼容性

r26d 是构建工具版本，不等于最低 Android 版本。原型的 `minSdk` 为 24（Android 7.0），默认从源码构建 `arm64-v8a`、`armeabi-v7a` 和 `x86_64`。目前只在 Android 14 的 ARM64 设备上做过运行验证，另外两种 ABI 已验证构建和打包。

当前 .NET 10 SDK 没有 Android 32 位 `x86` 的 NativeAOT 运行时包，不能直接编译该目标。若另有 ABI 匹配的预编译产物，可用 `-PlingcatX86NativeDir=/绝对路径` 将其加入 AAR。目录需包含 `lingcat_native.so`、`libsodium.so` 和匹配的 `libSystem.Security.Cryptography.Native.Android.jar`。仅传 `-PlingcatAbis=x86` 而没有预编译库时，构建会报错。
