<div align="center">
  <h1>LingCat</h1>
</div>
<br>

A lightweight and user-friendly IM project for everyone. Everything was rewritten in C#.

为每个人设计的一个轻量且用户友好的即时通讯项目. 相较上个版本, 本项目全部使用 C# 重写.

Due to lack of energy and time, this project will be developed by AI, but I will also check them as possible as I can, and edit myself when needed.

由于时间和精力不足, 本项目会由 AI 主导开发, 但我会检查这些代码, 并在需要时自我编辑.

This repo contains v1.x source code, and it's still working in progress.

本仓库包含 v1.x 的源代码, 并且仍在开发中.

### Project Structure 项目框架

通信方案: [HTTP/WS 内层加密与服务端身份验证](docs/transport-design.md)

客户端联调：[命令行客户端与 Android JNI 接入建议](docs/client-cli.md)

```
LingCat
├── src
│   ├── Client
│   │   ├── LingCat.Client.Cli (命令行客户端)
│   │   ├── LingCat.ClientProtocol (C# 客户端业务 API)
│   │   ├── LingCat.ClientProtocol.Java (Java 客户端协议与业务 API)
│   │   ├── LingCat.JavaNativeBridge (JNI 桥接)
│   │   └── LingCat.Client.Android (Android 客户端)
│   ├── Plugin
│   │   ├── LingCat.Plugin.Abstractions (服务端插件抽象层)
│   │   ├── LingCat.Plugin.Host (服务端插件宿主)
│   │   └── LingCat.Plugin.SDK (服务端插件开发框架)
│   ├── Server
│   │   ├── LingCat.Contracts (服务端内部契约)
│   │   ├── LingCat.Core (服务端核心)
│   │   ├── LingCat.Infrastructure (基础设施实现: 数据库、缓存、存储, etc.)
│   │   ├── LingCat.Server (服务端)
│   │   └── Modules
│   │       ├── LingCat.Modules.Calls (通话, 视频, 或会议功能)
│   │       ├── LingCat.Modules.Chat (会话管理: 私聊、群组会话等)
│   │       ├── LingCat.Modules.Groups (群组)
│   │       ├── LingCat.Modules.Media (媒体)
│   │       ├── LingCat.Modules.Messaging (消息收发)
│   │       ├── LingCat.Modules.Notifications (通知)
│   │       ├── LingCat.Modules.Presence (在线状态)
│   │       └── LingCat.Modules.Users (用户管理)
│   └── Shared
│       ├── LingCat.Protocol (客户端与服务端通信协议)
│       └── LingCat.Shared.Contracts (客户端与服务端共享契约)
└── tests
    ├── LingCat.IntegrationTests
    ├── LingCat.PluginTests
    ├── LingCat.ProtocolTests
    └── LingCat.UnitTests
```
