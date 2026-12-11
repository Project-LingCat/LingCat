# 最小客户端

`LingCat.Client.Cli` 引用 `LingCat.ClientProtocol` 的业务 API，并用 `LingCat.Protocol` 建立加密会话，可连接根地址或子路径部署的服务器。

## 复用客户端 API

`LingCat.ClientProtocol` 提供 `UserApi`、`ChatApi`，负责构造 Protobuf 请求和校验响应。客户端将会话的 `SendAsync` 传给这些 API，例如 `await ChatApi.GetMyChatsAsync(session.SendAsync)`。业务 API 只依赖 `SendRpcAsync` 委托，Blazor 可传入适用于其运行环境的传输实现。浏览器内运行时仍需接入兼容浏览器的 Noise 传输；JavaScript / TypeScript 客户端可用同一份 `rpc_v1.proto` 生成消息类。

1. 按[服务端联调配置](transport-design.md#配置)生成传输密钥和账号密钥并启动服务。
2. 运行下面的命令。首次连接时，通过独立可信渠道核对终端显示的公钥指纹，再输入 `yes`。Noise 握手成功后，客户端才保存公钥并提示输入登录 Key，输入不回显。

```sh
# 将 YOUR_USER_UUID 换成服务端生成的 UserId
dotnet run --project src/Client/LingCat.Client.Cli -- http://localhost:5204/ YOUR_USER_UUID direct self
dotnet run --project src/Client/LingCat.Client.Cli -- http://localhost:5204/ YOUR_USER_UUID chats
dotnet run --project src/Client/LingCat.Client.Cli -- http://localhost:5204/ YOUR_USER_UUID watch
```

在另一终端使用 `send <会话UUID> "你好"`。`watch` 会打印收到的事件；断线后可手动用 `chats` 和 `history <会话UUID> [最后处理的序号]` 补拉。发送结果不确定时，可以在 `send` 命令末尾带上上次打印的 `client_message_id` 重试。输出为逐行 JSON。

公钥默认保存在用户的本地应用数据目录 `LingCat/Cli`，也可用 `LINGCAT_CLI_CONFIG_DIR` 指定目录。公钥变化会拒绝连接。非交互运行可通过可信渠道取得服务端公钥，用 `LINGCAT_SERVER_PUBLIC_KEY`（Base64）指定；登录密钥通过 `LINGCAT_LOGIN_KEY`（Base64）提供。不要把登录密钥作为命令行参数或写进仓库。

## Android：Kotlin / Java 调用原生库

已在 `arm64-v8a` Android 14 真机验证：Java 可以调用 C# 直接导出的 JNI 函数，传入 Protobuf Lite `byte[]`，并用可信公钥完成真实 Noise 握手。构建与部署步骤见 [Android 原型](android-prototype.md)。正式客户端可继续用同一份 `rpc_v1.proto` 生成消息类，把 UI、指纹确认、固定公钥持久化和凭证存储留在 Android 应用侧。

### NativeAOT 验证

Linux x64 上已验证 CLI 的 NativeAOT 发布。公钥发现和 CLI 输出所用的 `System.Text.Json` 已改为源生成。现有 `Google.Protobuf` 生成的消息类和二进制编解码已通过实际登录、消息收发和 WebSocket 推送验证，无需修改 `.proto`。JNI 边界可以传 Protobuf 二进制，避免向 Kotlin 暴露 .NET 对象或 JSON 格式化层。

```sh
dotnet publish src/Client/LingCat.Client.Cli -c Release -r linux-x64 -p:PublishAot=true
```

这个命令产出的是 Linux 可执行文件。Android 共享库使用单独的发布步骤。
