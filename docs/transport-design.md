# LingCat v1 通信层方案

当前已实现 HTTP/HTTPS 的加密登录、私聊与媒体 RPC，以及 WS/WSS 的加密私聊事件推送。注册和凭证刷新尚未接入。

## 保护范围

业务数据只在客户端和 LingCat 服务进程中解密。反向代理即使终止外层 TLS，也不持有内层会话密钥。登录、刷新凭证、私聊读写、消息和业务错误都放在内层加密记录里。LingCat 服务端仍能读取这些数据；未来的聊天端到端加密另行设计。

默认使用 HTTPS/WSS，同时支持普通 HTTP/WS 承载同一套内层加密协议。外层 HTTP 的路径、头、报文长度、时序和连接地址仍对中间节点可见。中间节点可以丢弃或延迟流量，但不能在不被发现的情况下更改已认证的内层记录。

## 服务端入口

| 入口 | 用法 |
| --- | --- |
| `POST /api/v1/session` | 完成内层握手，返回握手响应及供后续请求查找会话的不透明句柄。握手阶段不发送业务数据或账号凭证。 |
| `POST /api/v1/rpc` | 普通 HTTP 或 HTTPS 二进制请求，一次提交一条加密记录并读回一条加密响应。外层不携带业务方法、用户 ID 或账号凭证。 |
| `/ws/v1` | WS 或 WSS 二进制长连接；在同一连接上握手、登录，然后接收加密事件。 |

HTTP 请求体使用 `application/octet-stream`。外层状态码只反映 HTTP 接入或会话传输层状态；业务结果和错误码放在加密响应体中，客户端只有在验证响应后才认定业务结果有效。会话句柄仅用于路由到内层会话，不能代替认证。会话响应禁止缓存。

内层使用 Protobuf `PackageRequest` / `PackageResponse`，承载 `request_id` 和类型化的请求或响应；主动推送采用 `PackageEvent`。消息类型使用 PascalCase，字段使用 snake_case。调用者由服务端认证会话决定；自聊时 `peer_user_id` 填自己的 ID。

## 握手与服务端身份

HTTP 首版使用 Noise.NET 的 `Noise_NK_25519_ChaChaPoly_SHA256`（底层依赖 libsodium）：客户端预先信任服务端静态公钥，服务端通过握手证明持有私钥。协议版本及用途通过握手上下文 `LingCat/http-rpc/v1` 绑定，握手错误或记录验证失败不会降级为明文业务请求。握手的第二条消息携带加密的 32 字节会话句柄；客户端以十六进制在后续请求的 `LingCat-Session` 头发送它。

首次部署时，由管理员通过可信渠道提供服务端公钥或指纹，例如随客户端配置分发，或通过独立渠道核对。不能在未经验证的普通 HTTP 首连中自动信任服务端报出的公钥；如果中间人能同时换掉公钥，内层加密就无法证明连接的是真正的服务器。换钥也需要可信的分发路径。浏览器客户端本身必须来自可信来源；从普通 HTTP 下载的页面脚本可以被中途替换，即使脚本原本实现了加密。

推荐用管理员从可信环境导出的连接配置或二维码，包含服务器地址、协议版本和 Noise 服务端公钥；客户端导入后按服务器保存固定公钥。若后续提供可选的 `GET /.well-known/lingcat`，该接口用于发现地址和候选公钥。信任域名和 TLS 终止点的 HTTPS 部署可以用标准证书校验建立首次信任；普通 HTTP 或不信任代理的部署，推荐通过独立渠道核对 `SHA-256` 指纹（对原始 32 字节公钥计算），或直接导入可信公钥。从同一个不可信响应获取公钥和指纹不算独立核对。

如果用户只有服务器地址，也可将 TOFU（首次使用时信任）作为显式选择：`ServerDiscovery.ConnectAsync` 在无固定公钥时要求调用方确认候选指纹，并在 Noise 握手成功后返回经过握手验证的公钥。客户端应用负责按服务器保存公钥，再发送登录凭证；之后把保存的公钥传回 `ConnectAsync`，并使用同一个公钥连接 WebSocket。TOFU 能发现后续的公钥替换，但无法防止首次连接时的中间人；需要首连也可信时，应使用独立核对或导入。发现的公钥与已固定公钥不符时不自动覆盖。

### 发现入口与反代部署

- 只输入站点地址时，请求 `GET /.well-known/lingcat`。`LingCat.Server` 从现有 Noise 私钥派生公钥，返回 JSON `version`、`public_key`（Base64）和 `base_path`（同源路径）。默认 `base_path` 为 `/`；部署在 `/lingcat/` 时设置 `Transport__BasePath=/lingcat/`。
- 显式输入 `https://example.org/lingcat/` 时，客户端请求 `/lingcat/api/v1/discovery`，并以用户输入的路径为准，之后访问 `/lingcat/api/v1/session`、`/lingcat/api/v1/rpc` 和 `/lingcat/ws/v1`。反代可以保留或剥掉部署前缀；保留时由服务器的 `Transport:BasePath` 处理。
- 如果反代只代理 `/lingcat/`，显式地址即可使用。若也想让用户只填站点地址，再单独把 `/.well-known/lingcat` 转给 LingCat，或由反代直接提供同格式文档；无需转发整个站点根路径。客户端 HTTP handler 建议关闭自动重定向。

## HTTP 会话与重试

HTTP 与 WebSocket 分别建立独立内层会话，不共享密钥或收发序号。v1 的 HTTP 会话同时最多一个在途 RPC，由客户端串行发送，服务端保证同一会话的状态不会被并发推进。会话设置过期时间和数量上限，握手与记录均设置大小和超时限制。

超时或记录状态不同步时，客户端废弃会话并重新握手，不原样重发旧密文。若业务操作结果未知，只能在新会话中重试天然幂等的操作，或使用服务端持久化的业务幂等键。`request_id` 用于关联请求和响应，本身不保证重试幂等。纯 HTTP 客户端可通过加密 RPC 按游标轮询同步；需要主动推送时使用 WebSocket。

## WebSocket 推送与补拉

- `/ws/v1` 使用同一可信服务端公钥和独立 Noise 上下文 `LingCat/ws-events/v1`。两条握手消息均不含业务数据；握手后第一条加密记录为 `UserLoginRequest`。登录成功后服务端才发送 `PackageEvent`。每条 WebSocket 二进制消息承载一条 Noise 记录。
- 私聊消息首次提交 SQLite 后，服务端向双方的在线连接投递 `ChatMessageCreated`；自聊的每条连接只投递一次。幂等重试返回原消息，不再推送。HTTP 继续负责发消息、历史查询和媒体传输。
- 推送是尽力投递：连接最长 30 分钟，慢连接的发送队列有上限，断线期间不会缓存事件。并发提交的推送可能乱序。重连后按各会话最后已连续处理的 `sequence` 补拉；发现序号缺口也应补拉，合并历史与事件时按 `message_id` 去重。
- 客户端可用 `EncryptedWebSocketSession.ConnectAsync` 登录并调用 `ReceiveAsync` 接收事件。端到端示例见 [EncryptedHttpTests.cs](../tests/LingCat.IntegrationTests/EncryptedHttpTests.cs)。

## 本地联调

### 会话列表与重连

`GetMyChatsRequest` 列出当前登录用户参与的会话，包含 `chat_id`、最后活动时间、最新消息序号及对应类型的详情。私聊（含自聊）返回 `direct.peer_user_id`，群聊返回 `group.group_id` 和 `group.name`。

`CreateGroupRequest` 创建群组及其唯一会话，创建者自动成为成员。群主可通过 `AddGroupMemberRequest` 添加已配置用户，重复添加是幂等的。当前成员可以读取完整群历史和引用的附件；新消息提交后向在线成员推送。非成员无法列表发现、读写群消息或通过群消息下载附件。

列表按 `chat_id` 分页，`limit` 可指定 1–64，省略或为 0 时使用 64。首次不传 `after_chat_id`，续页传 `next_after_chat_id`，返回空游标时结束。列表需要按活动时间展示时由客户端排序。跨页不是固定快照，扫描期间新建且排在已读游标之前的会话需下次全量扫描才能发现。

重连时先接收实时事件，再从头扫描会话列表。将每个会话的 `last_message_sequence` 与本地最后连续处理的序号比较；新发现的会话从 0 补拉。实时事件和历史按 `message_id` 合并去重。

### 文本消息

- `SendChatMessageRequest` 包含 `chat_id`、`client_message_id`（非空 UUID）和 `text`（非空白，UTF-8 最多 1536 字节）。发送者从会话身份取得。请求结果未知时用原 `client_message_id` 和相同正文重试；同一会话、同一发送者、同一 ID 搭配不同正文会收到 `Conflict`。
- `GetChatMessagesRequest` 按会话内序号正序返回 `sequence > after_sequence` 的消息。首拉传 `0`，后续带上处理完的 `next_after_sequence`。`limit` 省略或为 `0` 时读 8 条，也可显式指定 1–8 条；`has_more` 为真时可以继续拉取。重连并登录后使用原游标。空页保留原游标。

### 富文本与内联附件

- 客户端编辑器把输入转换成 `text` 和 `entities`，服务端不解析 Markdown。实体使用最终正文的 UTF-16 `offset` / `length`（与 v0.1 的 JavaScript 字符串索引一致）；范围不重叠，也不能切开代理对。服务端按位置保存并返回实体。每条最多 32 个实体，附加元数据合计最多 2048 字节。
- 支持粗体、斜体、代码、删除线、剧透、HTTP(S) 链接，以及用户、会话和回复的 UUID 引用。附件占据正文中的 `[附件]`，可以放在开头、中间或结尾，也可以连续放多个。`InlineAttachment` 只保存资源 UUID 和展示名（最多 128 UTF-8 字节）；上传、去重和下载授权见 [Media 设计](media-design.md)。
- 重试不仅需要相同正文，还需要相同实体内容；实体提交顺序不同不影响去重。富文本历史响应可能在达到 `limit` 前装满加密记录，此时 `has_more` 为真，继续使用返回的 `next_after_sequence`。

### 配置

先在可信环境执行：

```sh
dotnet run --project src/Server/LingCat.Server -- generate-transport-key
dotnet run --project src/Server/LingCat.Server -- generate-login-key
```

将 `PrivateKey` 放入服务端配置 `Transport:PrivateKey`，将 `KeyHash` 放入 `Transport:Accounts:<UserId>`。例如可通过 `Transport__PrivateKey` 和 `Transport__Accounts__<UserId>` 环境变量注入；不要将私钥或登录 `Key` 提交到仓库。客户端经可信渠道取得 `PublicKey`、自己的 `UserId` 和 `Key`。联调账号使用命令生成的随机密钥，不使用人选密码；重新握手后需要重新登录。默认数据库为 `lingcat.db`，可通过 `ConnectionStrings:LingCat` 修改。

使用 `HttpClient`（建议关闭自动重定向），将 `BaseAddress` 指向服务根地址，例如 `http://localhost:5204/`。用 `EncryptedHttpSession.ConnectAsync` 传入 Base64 解码的服务端公钥，随后用 `SendAsync` 发送 `PackageRequest`；登录时把 Base64 解码的 `Key` 写入 `UserLoginRequest.login_key`。端到端调用示例见 [EncryptedHttpTests.cs](../tests/LingCat.IntegrationTests/EncryptedHttpTests.cs)。
