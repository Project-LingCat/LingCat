using System.Net;
using System.Security.Cryptography;

using Google.Protobuf;

using LingCat.Protocol;
using LingCat.Protocol.V1;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LingCat.IntegrationTests;

public sealed class EncryptedHttpTests : IAsyncLifetime
{
    private readonly Noise.KeyPair _serverKey = Noise.KeyPair.Generate();
    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _otherUser = Guid.NewGuid();
    private readonly Guid _outsider = Guid.NewGuid();
    private readonly byte[] _loginKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _otherLoginKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _outsiderKey = RandomNumberGenerator.GetBytes(32);
    private readonly DirectoryInfo _mediaRoot = Directory.CreateTempSubdirectory("lingcat-media-");
    private readonly SqliteConnection _anchor = new($"Data Source=lingcat-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False;Foreign Keys=True");
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        await _anchor.OpenAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Transport:PrivateKey"] = Convert.ToBase64String(_serverKey.PrivateKey),
                [$"Transport:Accounts:{_user:D}"] = Convert.ToBase64String(SHA256.HashData(_loginKey)),
                [$"Transport:Accounts:{_otherUser:D}"] = Convert.ToBase64String(SHA256.HashData(_otherLoginKey)),
                [$"Transport:Accounts:{_outsider:D}"] = Convert.ToBase64String(SHA256.HashData(_outsiderKey)),
                ["ConnectionStrings:LingCat"] = _anchor.ConnectionString,
                ["Media:Root"] = _mediaRoot.FullName
            }));
        });
        _factory.UseKestrel(0);
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _anchor.DisposeAsync();
        _mediaRoot.Delete(recursive: true);
        _serverKey.Dispose();
        CryptographicOperations.ZeroMemory(_loginKey);
        CryptographicOperations.ZeroMemory(_otherLoginKey);
        CryptographicOperations.ZeroMemory(_outsiderKey);
    }

    [Fact]
    public async Task Discovery_supports_root_and_explicit_mount_and_rejects_a_changed_pin()
    {
        await using var mounted = _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Transport:BasePath"] = "/lingcat" })));
        mounted.UseKestrel(0);
        var address = new Uri(mounted.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single());
        using var http = mounted.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = address, AllowAutoRedirect = false });
        var discovered = await ServerDiscovery.ConnectAsync(http, address, null, (candidate, _) =>
        {
            Assert.Equal(Convert.ToHexString(SHA256.HashData(_serverKey.PublicKey)), candidate.Fingerprint);
            return Task.FromResult(true);
        });
        using var session = discovered.Session;
        Assert.Equal("/lingcat/", discovered.Identity.BaseAddress.AbsolutePath);
        Assert.Equal("/lingcat/ws/v1", discovered.Identity.WebSocketAddress.AbsolutePath);
        Assert.Equal(address.Port, discovered.Identity.WebSocketAddress.Port);
        Assert.Equal(_user.ToString("D"), (await session.SendAsync(Login(_user, _loginKey))).UserLogin.UserId);
        using var events = await EncryptedWebSocketSession.ConnectAsync(discovered.Identity.WebSocketAddress,
            discovered.Identity.GetPublicKey(), Login(_user, _loginKey).UserLogin);

        var direct = await ServerDiscovery.ConnectAsync(http, new Uri(address, "/lingcat"), discovered.Identity.GetPublicKey());
        using var directSession = direct.Session;
        Assert.Equal(discovered.Identity, direct.Identity);
        using var other = Noise.KeyPair.Generate();
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            ServerDiscovery.ConnectAsync(http, address, other.PublicKey));
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() =>
            ServerDiscovery.ConnectAsync(http, address, null));
    }

    [Fact]
    public async Task Plain_http_carries_encrypted_login_and_self_chat()
    {
        using var http = CreateClient();
        Assert.Equal("http", http.BaseAddress!.Scheme);
        using var session = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var create = new PackageRequest
        {
            GetOrCreateDirectChat = new GetOrCreateDirectChatRequest { PeerUserId = _user.ToString("D") }
        };
        Assert.Equal(RpcError.Unauthenticated, (await session.SendAsync(create)).Error.Code);
        Assert.Equal(RpcError.Unauthenticated, (await session.SendAsync(Login(_user, _otherLoginKey))).Error.Code);
        Assert.Equal(_user.ToString("D"), (await session.SendAsync(Login(_user, _loginKey))).UserLogin.UserId);

        var chat = (await session.SendAsync(create)).GetOrCreateDirectChat.Chat;
        Assert.Equal(_user.ToString("D"), chat.UserAId);
        Assert.Equal(chat.UserAId, chat.UserBId);
        Assert.Equal(chat.ChatId, (await session.SendAsync(create)).GetOrCreateDirectChat.Chat.ChatId);
        var query = new PackageRequest { QueryChatInfo = new QueryChatInfoRequest { ChatId = chat.ChatId } };
        Assert.Equal(chat, (await session.SendAsync(query)).QueryChatInfo.Chat);

        using var otherSession = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        Assert.Equal(_otherUser.ToString("D"), (await otherSession.SendAsync(Login(_otherUser, _otherLoginKey))).UserLogin.UserId);
        Assert.Equal(RpcError.NotFound, (await otherSession.SendAsync(query)).Error.Code);
    }

    [Fact]
    public async Task Messages_can_be_retried_and_read_after_reconnecting()
    {
        using var http = CreateClient();
        using var session = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var chatId = await OpenSelfChatAsync(session);
        var first = new PackageRequest
        {
            SendChatMessage = new SendChatMessageRequest
            {
                ChatId = chatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = "第一条消息"
            }
        };
        var saved = (await session.SendAsync(first)).SendChatMessage.Message;
        Assert.Equal(1, saved.Sequence);
        Assert.Equal(_user.ToString("D"), saved.SenderId);
        Assert.Equal(first.SendChatMessage.Text, saved.Text);

        using var reconnected = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        await reconnected.SendAsync(Login(_user, _loginKey));
        Assert.Equal(saved, (await reconnected.SendAsync(first)).SendChatMessage.Message);
        var changed = first.Clone();
        changed.SendChatMessage.Text = "不同正文";
        Assert.Equal(RpcError.Conflict, (await reconnected.SendAsync(changed)).Error.Code);

        var second = first.Clone();
        second.SendChatMessage.ClientMessageId = Guid.NewGuid().ToString("D");
        second.SendChatMessage.Text = "第二条消息";
        var savedSecond = (await reconnected.SendAsync(second)).SendChatMessage.Message;
        Assert.Equal(2, savedSecond.Sequence);

        var read = new PackageRequest { GetChatMessages = new GetChatMessagesRequest { ChatId = chatId, Limit = 1 } };
        var firstPage = (await reconnected.SendAsync(read)).GetChatMessages;
        Assert.Equal(saved, Assert.Single(firstPage.Messages));
        Assert.True(firstPage.HasMore);
        read.GetChatMessages.AfterSequence = firstPage.NextAfterSequence;
        var next = (await reconnected.SendAsync(read)).GetChatMessages;
        Assert.Equal(savedSecond, Assert.Single(next.Messages));
        Assert.False(next.HasMore);
        read.GetChatMessages.AfterSequence = next.NextAfterSequence;
        var empty = (await reconnected.SendAsync(read)).GetChatMessages;
        Assert.Empty(empty.Messages);
        Assert.Equal(2, empty.NextAfterSequence);

        var summary = (await reconnected.SendAsync(new PackageRequest
        {
            QueryChatInfo = new QueryChatInfoRequest { ChatId = chatId }
        })).QueryChatInfo.Chat;
        Assert.Equal(savedSecond.MessageId, summary.LastMessageId);
        Assert.Equal(savedSecond.Sequence, summary.LastMessageSequence);

        using var other = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        Assert.Equal(RpcError.Unauthenticated, (await other.SendAsync(read)).Error.Code);
        await other.SendAsync(Login(_otherUser, _otherLoginKey));
        Assert.Equal(RpcError.NotFound, (await other.SendAsync(read)).Error.Code);
        Assert.Equal(RpcError.NotFound, (await other.SendAsync(second)).Error.Code);
    }

    [Fact]
    public async Task Concurrent_sessions_assign_unique_sequences_and_deduplicate_retries()
    {
        using var http = CreateClient();
        using var first = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        using var second = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var chatId = await OpenSelfChatAsync(first);
        await second.SendAsync(Login(_user, _loginKey));

        PackageRequest Send() => new()
        {
            SendChatMessage = new SendChatMessageRequest
            {
                ChatId = chatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = "并发消息"
            }
        };

        var duplicate = Send();
        var replies = await Task.WhenAll(first.SendAsync(duplicate), second.SendAsync(duplicate));
        Assert.Equal(replies[0].SendChatMessage.Message, replies[1].SendChatMessage.Message);
        var distinct = await Task.WhenAll(first.SendAsync(Send()), second.SendAsync(Send()));
        Assert.Equal(new long[] { 2, 3 }, distinct.Select(reply => reply.SendChatMessage.Message.Sequence).Order());
        var page = (await first.SendAsync(new PackageRequest
        {
            GetChatMessages = new GetChatMessagesRequest { ChatId = chatId }
        })).GetChatMessages;
        Assert.Equal(new long[] { 1, 2, 3 }, page.Messages.Select(message => message.Sequence));
    }

    [Fact]
    public async Task Rich_text_preserves_inline_attachment_order_and_participates_in_retry_identity()
    {
        using var http = CreateClient();
        using var session = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var chatId = await OpenSelfChatAsync(session);
        const string text = "🐱粗体[附件]中间[附件]链接";
        var firstFile = new MessageEntity
        {
            Type = MessageEntityType.Attachment, Offset = 4, Length = 4,
            Attachment = new InlineAttachment { ResourceId = await UploadAsync(session, [1, 2]), Name = "图.png" }
        };
        var secondFile = firstFile.Clone();
        secondFile.Offset = 10;
        secondFile.Attachment.ResourceId = await UploadAsync(session, [3, 4]);
        secondFile.Attachment.Name = "文档.pdf";
        var bold = new MessageEntity { Type = MessageEntityType.Bold, Offset = 2, Length = 2 };
        var link = new MessageEntity { Type = MessageEntityType.Link, Offset = 14, Length = 2, Target = "https://example.org/" };
        var request = new PackageRequest
        {
            SendChatMessage = new SendChatMessageRequest { ChatId = chatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = text }
        };
        request.SendChatMessage.Entities.AddRange([secondFile, bold, link, firstFile]);
        var saved = (await session.SendAsync(request)).SendChatMessage.Message;
        Assert.Equal(text, saved.Text);
        Assert.Equal(new[] { bold, firstFile, secondFile, link }, saved.Entities.ToArray());

        var retry = request.Clone();
        retry.SendChatMessage.Entities.Clear();
        retry.SendChatMessage.Entities.AddRange([bold, firstFile, secondFile, link]);
        Assert.Equal(saved, (await session.SendAsync(retry)).SendChatMessage.Message);
        retry.SendChatMessage.Entities[1].Attachment.Name = "其他.png";
        Assert.Equal(RpcError.Conflict, (await session.SendAsync(retry)).Error.Code);

        var malformed = request.Clone();
        malformed.SendChatMessage.Entities[1].Offset = 1; // Split the emoji surrogate pair.
        Assert.Equal(RpcError.InvalidRequest, (await session.SendAsync(malformed)).Error.Code);
        malformed = request.Clone();
        malformed.SendChatMessage.Entities[2].Target = "javascript:alert(1)";
        Assert.Equal(RpcError.InvalidRequest, (await session.SendAsync(malformed)).Error.Code);
        malformed = request.Clone();
        malformed.SendChatMessage.Entities[0].Offset = 9;
        Assert.Equal(RpcError.InvalidRequest, (await session.SendAsync(malformed)).Error.Code);

        var page = (await session.SendAsync(new PackageRequest
        {
            GetChatMessages = new GetChatMessagesRequest { ChatId = chatId }
        })).GetChatMessages;
        Assert.Equal(saved, Assert.Single(page.Messages));
    }

    [Fact]
    public async Task Rich_history_page_respects_record_limit_without_skipping_messages()
    {
        using var http = CreateClient();
        using var session = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var chatId = await OpenSelfChatAsync(session);
        for (int i = 0; i < 8; i++)
        {
            var send = new SendChatMessageRequest
            {
                ChatId = chatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = new string('x', 1536)
            };
            send.Entities.Add(new MessageEntity
            {
                Type = MessageEntityType.Link, Length = 1, Target = "https://example.org/" + new string('a', 900)
            });
            Assert.NotNull((await session.SendAsync(new PackageRequest { SendChatMessage = send })).SendChatMessage);
        }

        var read = new PackageRequest { GetChatMessages = new GetChatMessagesRequest { ChatId = chatId } };
        var firstPage = (await session.SendAsync(read)).GetChatMessages;
        Assert.True(firstPage.HasMore);
        Assert.InRange(firstPage.Messages.Count, 1, 7);
        read.GetChatMessages.AfterSequence = firstPage.NextAfterSequence;
        var secondPage = (await session.SendAsync(read)).GetChatMessages;
        Assert.False(secondPage.HasMore);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => (long)i), firstPage.Messages.Concat(secondPage.Messages).Select(m => m.Sequence));
    }

    [Fact]
    public async Task Media_deduplicates_files_but_authorizes_each_message_resource_separately()
    {
        using var http = CreateClient();
        using var owner = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        using var peer = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        await owner.SendAsync(Login(_user, _loginKey));
        await peer.SendAsync(Login(_otherUser, _otherLoginKey));
        var chat = (await owner.SendAsync(new PackageRequest
        {
            GetOrCreateDirectChat = new() { PeerUserId = _otherUser.ToString("D") }
        })).GetOrCreateDirectChat.Chat;
        var data = RandomNumberGenerator.GetBytes(13_000);
        var resource = await UploadAsync(owner, data);
        var separate = await UploadAsync(peer, data);
        Assert.NotEqual(resource, separate);
        Assert.Single(Directory.EnumerateFiles(Path.Combine(_mediaRoot.FullName, "blobs"), "*", SearchOption.AllDirectories));

        var read = new PackageRequest { ReadMediaChunk = new() { ResourceId = resource } };
        Assert.Equal(RpcError.NotFound, (await peer.SendAsync(read)).Error.Code);
        var send = new SendChatMessageRequest
        {
            ChatId = chat.ChatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = "[附件][附件]"
        };
        send.Entities.Add(new MessageEntity
        {
            Type = MessageEntityType.Attachment, Length = 4, Attachment = new() { ResourceId = separate, Name = "one" }
        });
        send.Entities.Add(new MessageEntity
        {
            Type = MessageEntityType.Attachment, Offset = 4, Length = 4, Attachment = new() { ResourceId = resource, Name = "two" }
        });
        Assert.Equal(RpcError.NotFound, (await owner.SendAsync(new PackageRequest { SendChatMessage = send })).Error.Code);
        send.Entities[0].Attachment.ResourceId = resource;
        var message = (await owner.SendAsync(new PackageRequest { SendChatMessage = send })).SendChatMessage.Message;
        Assert.Equal(1, message.Sequence);
        Assert.Equal(2, message.Entities.Count);
        read.ReadMediaChunk.MessageId = message.MessageId;
        var first = (await peer.SendAsync(read)).Media;
        read.ReadMediaChunk.Offset = first.NextOffset;
        var second = (await peer.SendAsync(read)).Media;
        Assert.Equal(data, first.Data.Concat(second.Data).ToArray());
        Assert.Equal(data.Length, second.NextOffset);
    }

    [Fact]
    public async Task Avatar_requires_owned_image_and_is_readable_as_current_profile_photo()
    {
        using var http = CreateClient();
        using var owner = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        using var viewer = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        await owner.SendAsync(Login(_user, _loginKey));
        await viewer.SendAsync(Login(_otherUser, _otherLoginKey));

        using var image = new SkiaSharp.SKBitmap(1, 1);
        image.Erase(SkiaSharp.SKColors.Red);
        using var bytes = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var photo = bytes.ToArray();
        var resource = await UploadAsync(owner, photo);
        var invalidResource = await UploadAsync(owner, [1, 2, 3]);
        var set = new PackageRequest { SetUserAvatar = new() { ResourceId = invalidResource } };
        Assert.Equal(RpcError.InvalidRequest, (await owner.SendAsync(set)).Error.Code);
        set.SetUserAvatar.ResourceId = resource;
        Assert.Equal(RpcError.NotFound, (await viewer.SendAsync(set)).Error.Code);
        Assert.Equal(resource, (await owner.SendAsync(set)).Media.ResourceId);

        var read = new PackageRequest { ReadUserAvatar = new() { UserId = _user.ToString("D") } };
        var response = (await viewer.SendAsync(read)).Media;
        Assert.Equal("image/png", response.ContentType);
        Assert.Equal(photo, response.Data.ToByteArray());
        var generic = new PackageRequest { ReadMediaChunk = new() { ResourceId = resource } };
        Assert.Equal(RpcError.NotFound, (await viewer.SendAsync(generic)).Error.Code);
        await owner.SendAsync(new PackageRequest { SetUserAvatar = new() });
        Assert.Equal(RpcError.NotFound, (await viewer.SendAsync(read)).Error.Code);
        Assert.Equal(photo, (await owner.SendAsync(generic)).Media.Data.ToByteArray());
    }

    private static async Task<string> UploadAsync(EncryptedHttpSession session, byte[] bytes)
    {
        var begin = await session.SendAsync(new PackageRequest { BeginMediaUpload = new() { Size = bytes.Length } });
        var uploadId = begin.Media.UploadId;
        for (int offset = 0; offset < bytes.Length;)
        {
            int length = Math.Min(12 * 1024, bytes.Length - offset);
            var write = new PackageRequest { WriteMediaChunk = new()
            {
                UploadId = uploadId, Offset = offset, Data = ByteString.CopyFrom(bytes, offset, length)
            } };
            var result = await session.SendAsync(write);
            Assert.Equal(offset + length, result.Media.NextOffset);
            if (offset == 0) Assert.Equal(result.Media, (await session.SendAsync(write)).Media);
            offset += length;
        }
        var finish = new PackageRequest { CompleteMediaUpload = new() { UploadId = uploadId } };
        var completed = (await session.SendAsync(finish)).Media;
        Assert.Equal(completed, (await session.SendAsync(finish)).Media);
        return completed.ResourceId;
    }

    [Fact]
    public async Task WebSocket_pushes_committed_messages_to_devices_and_offline_peer_can_sync_attachment()
    {
        using var http = CreateClient();
        var endpoint = new UriBuilder(http.BaseAddress!) { Scheme = "ws", Path = WebSocketNoiseProtocol.Path }.Uri;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var sender = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey, ct);
        await sender.SendAsync(Login(_user, _loginKey), ct);
        var chat = (await sender.SendAsync(new PackageRequest
        {
            GetOrCreateDirectChat = new() { PeerUserId = _otherUser.ToString("D") }
        }, ct)).GetOrCreateDirectChat.Chat;

        var bytes = new byte[] { 2, 7, 42 };
        var resource = await UploadAsync(sender, bytes);
        PackageRequest Send() => new()
        {
            SendChatMessage = new SendChatMessageRequest
            {
                ChatId = chat.ChatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = "文件：[附件]",
                Entities = { new MessageEntity
                {
                    Type = MessageEntityType.Attachment, Offset = 3, Length = 4,
                    Attachment = new InlineAttachment { ResourceId = resource, Name = "file.bin" }
                } }
            }
        };

        using var senderEvents = await EncryptedWebSocketSession.ConnectAsync(endpoint, _serverKey.PublicKey,
            Login(_user, _loginKey).UserLogin, ct);
        long cursor;
        using (var peerEvents = await EncryptedWebSocketSession.ConnectAsync(endpoint, _serverKey.PublicKey,
                   Login(_otherUser, _otherLoginKey).UserLogin, ct))
        using (var secondDevice = await EncryptedWebSocketSession.ConnectAsync(endpoint, _serverKey.PublicKey,
                   Login(_otherUser, _otherLoginKey).UserLogin, ct))
        {
            var request = Send();
            var saved = (await sender.SendAsync(request, ct)).SendChatMessage.Message;
            Assert.Equal(saved, (await peerEvents.ReceiveAsync(ct))?.ChatMessageCreated.Message);
            Assert.Equal(saved, (await secondDevice.ReceiveAsync(ct))?.ChatMessageCreated.Message);
            Assert.Equal(saved, (await senderEvents.ReceiveAsync(ct))?.ChatMessageCreated.Message);
            Assert.Equal(saved, (await sender.SendAsync(request, ct)).SendChatMessage.Message);
            var next = (await sender.SendAsync(Send(), ct)).SendChatMessage.Message;
            Assert.Equal(next, (await peerEvents.ReceiveAsync(ct))?.ChatMessageCreated.Message);
            Assert.Equal(next, (await secondDevice.ReceiveAsync(ct))?.ChatMessageCreated.Message);
            cursor = next.Sequence;
        }

        var missed = (await sender.SendAsync(Send(), ct)).SendChatMessage.Message;
        using var reconnected = await EncryptedWebSocketSession.ConnectAsync(endpoint, _serverKey.PublicKey,
            Login(_otherUser, _otherLoginKey).UserLogin, ct);
        using var peer = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey, ct);
        await peer.SendAsync(Login(_otherUser, _otherLoginKey), ct);
        var page = (await peer.SendAsync(new PackageRequest
        {
            GetChatMessages = new() { ChatId = chat.ChatId, AfterSequence = cursor }
        }, ct)).GetChatMessages;
        Assert.Equal(missed, Assert.Single(page.Messages));
        var download = (await peer.SendAsync(new PackageRequest
        {
            ReadMediaChunk = new() { ResourceId = resource, MessageId = missed.MessageId }
        }, ct)).Media;
        Assert.Equal(bytes, download.Data.ToByteArray());
    }

    [Fact]
    public async Task WebSocket_rejects_incorrect_pin_and_login_key()
    {
        using var http = CreateClient();
        var endpoint = new UriBuilder(http.BaseAddress!) { Scheme = "ws", Path = WebSocketNoiseProtocol.Path }.Uri;
        using var wrongKey = Noise.KeyPair.Generate();
        await Assert.ThrowsAsync<CryptographicException>(() => EncryptedWebSocketSession.ConnectAsync(
            endpoint, wrongKey.PublicKey, Login(_user, _loginKey).UserLogin));
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() => EncryptedWebSocketSession.ConnectAsync(
            endpoint, _serverKey.PublicKey, Login(_user, _otherLoginKey).UserLogin));
    }

    [Fact]
    public async Task My_chats_discovers_an_offline_conversation_and_pages_only_the_callers_chats()
    {
        using var http = CreateClient();
        using var sender = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var privateChat = await OpenSelfChatAsync(sender);
        var chat = (await sender.SendAsync(new PackageRequest
        {
            GetOrCreateDirectChat = new() { PeerUserId = _otherUser.ToString("D") }
        })).GetOrCreateDirectChat.Chat;
        var bytes = new byte[] { 10, 20, 30 };
        var resource = await UploadAsync(sender, bytes);
        var sent = (await sender.SendAsync(new PackageRequest
        {
            SendChatMessage = new()
            {
                ChatId = chat.ChatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = "[附件]",
                Entities = { new MessageEntity
                {
                    Type = MessageEntityType.Attachment, Length = 4,
                    Attachment = new() { ResourceId = resource, Name = "sample.bin" }
                } }
            }
        })).SendChatMessage.Message;

        using var peer = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var list = new PackageRequest { GetMyChats = new() { Limit = 1 } };
        Assert.Equal(RpcError.Unauthenticated, (await peer.SendAsync(list)).Error.Code);
        await peer.SendAsync(Login(_otherUser, _otherLoginKey));
        var discovered = (await peer.SendAsync(list)).GetMyChats;
        var summary = Assert.Single(discovered.Chats);
        Assert.Equal(chat.ChatId, summary.ChatId);
        Assert.Equal(_user.ToString("D"), summary.Direct.PeerUserId);
        Assert.Equal(sent.Sequence, summary.LastMessageSequence);
        Assert.Equal(sent.CreatedAtUnixMs, summary.LastActivityAtUnixMs);
        Assert.Empty(discovered.NextAfterChatId);

        var history = (await peer.SendAsync(new PackageRequest
        {
            GetChatMessages = new() { ChatId = summary.ChatId }
        })).GetChatMessages;
        var message = Assert.Single(history.Messages);
        Assert.Equal(sent, message);
        Assert.Equal(bytes, (await peer.SendAsync(new PackageRequest
        {
            ReadMediaChunk = new() { ResourceId = message.Entities[0].Attachment.ResourceId, MessageId = message.MessageId }
        })).Media.Data.ToByteArray());

        var first = (await sender.SendAsync(list)).GetMyChats;
        Assert.Equal(Assert.Single(first.Chats).ChatId, first.NextAfterChatId);
        list.GetMyChats.AfterChatId = first.NextAfterChatId;
        var second = (await sender.SendAsync(list)).GetMyChats;
        Assert.Empty(second.NextAfterChatId);
        var ownChats = first.Chats.Concat(second.Chats).ToDictionary(item => item.ChatId);
        Assert.Equal(_user.ToString("D"), ownChats[privateChat].Direct.PeerUserId);
        Assert.Equal(0, ownChats[privateChat].LastMessageSequence);
        Assert.Equal(_otherUser.ToString("D"), ownChats[chat.ChatId].Direct.PeerUserId);

        list.GetMyChats.AfterChatId = "invalid";
        Assert.Equal(RpcError.InvalidRequest, (await sender.SendAsync(list)).Error.Code);
    }

    [Fact]
    public async Task Group_members_discover_chat_receive_events_and_read_attachments()
    {
        using var http = CreateClient();
        using var owner = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        using var member = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        using var outsider = await EncryptedHttpSession.ConnectAsync(http, _serverKey.PublicKey);
        var self = await OpenSelfChatAsync(owner);
        await member.SendAsync(Login(_otherUser, _otherLoginKey));
        await outsider.SendAsync(Login(_outsider, _outsiderKey));
        var room = (await owner.SendAsync(new PackageRequest { CreateGroup = new() { Name = "测试群" } })).CreateGroup;
        var join = new PackageRequest { AddGroupMember = new() { GroupId = room.GroupId, UserId = _otherUser.ToString("D") } };
        var list = new PackageRequest { GetMyChats = new() { Limit = 1 } };
        Assert.Equal(RpcError.NotFound, (await outsider.SendAsync(join)).Error.Code);
        Assert.Empty((await member.SendAsync(list)).GetMyChats.Chats);
        Assert.NotNull((await owner.SendAsync(join)).AddGroupMember);
        Assert.NotNull((await owner.SendAsync(join)).AddGroupMember);
        Assert.Empty((await outsider.SendAsync(list)).GetMyChats.Chats);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var endpoint = new UriBuilder(http.BaseAddress!) { Scheme = "ws", Path = WebSocketNoiseProtocol.Path }.Uri;
        using var events = await EncryptedWebSocketSession.ConnectAsync(endpoint, _serverKey.PublicKey,
            Login(_otherUser, _otherLoginKey).UserLogin, timeout.Token);
        var bytes = new byte[] { 42, 7 };
        var resource = await UploadAsync(owner, bytes);
        var send = new PackageRequest { SendChatMessage = new()
        {
            ChatId = room.ChatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = "[附件]",
            Entities = { new MessageEntity { Type = MessageEntityType.Attachment, Length = 4,
                Attachment = new() { ResourceId = resource, Name = "group.bin" } } }
        } };
        Assert.Equal(RpcError.NotFound, (await outsider.SendAsync(send)).Error.Code);
        var saved = (await owner.SendAsync(send)).SendChatMessage.Message;
        Assert.Equal(saved, (await events.ReceiveAsync(timeout.Token))?.ChatMessageCreated.Message);
        var summary = Assert.Single((await member.SendAsync(list)).GetMyChats.Chats);
        Assert.Equal(room.GroupId, summary.Group.GroupId);
        Assert.Equal(room.Name, summary.Group.Name);
        Assert.Equal(saved.Sequence, summary.LastMessageSequence);
        var firstPage = (await owner.SendAsync(list)).GetMyChats;
        Assert.NotEmpty(firstPage.NextAfterChatId);
        var next = list.Clone();
        next.GetMyChats.AfterChatId = firstPage.NextAfterChatId;
        var secondPage = (await owner.SendAsync(next)).GetMyChats;
        Assert.Empty(secondPage.NextAfterChatId);
        Assert.Equal(new[] { self, room.ChatId }.Order(), firstPage.Chats.Concat(secondPage.Chats).Select(chat => chat.ChatId).Order());

        var history = new PackageRequest { GetChatMessages = new() { ChatId = summary.ChatId } };
        Assert.Equal(saved, Assert.Single((await member.SendAsync(history)).GetChatMessages.Messages));
        Assert.Equal(RpcError.NotFound, (await outsider.SendAsync(history)).Error.Code);
        var download = new PackageRequest { ReadMediaChunk = new() { ResourceId = resource, MessageId = saved.MessageId } };
        Assert.Equal(bytes, (await member.SendAsync(download)).Media.Data.ToByteArray());
        Assert.Equal(RpcError.NotFound, (await outsider.SendAsync(download)).Error.Code);
        var reply = (await member.SendAsync(new PackageRequest { SendChatMessage = new()
        {
            ChatId = room.ChatId, ClientMessageId = Guid.NewGuid().ToString("D"), Text = "收到"
        } })).SendChatMessage.Message;
        Assert.Equal(saved.Sequence + 1, reply.Sequence);
        Assert.Equal(_otherUser.ToString("D"), reply.SenderId);
    }

    private async Task<string> OpenSelfChatAsync(EncryptedHttpSession session)
    {
        await session.SendAsync(Login(_user, _loginKey));
        return (await session.SendAsync(new PackageRequest
        {
            GetOrCreateDirectChat = new GetOrCreateDirectChatRequest { PeerUserId = _user.ToString("D") }
        })).GetOrCreateDirectChat.Chat.ChatId;
    }

    [Fact]
    public async Task Incorrect_server_pin_is_rejected()
    {
        using var http = CreateClient();
        using var otherKey = Noise.KeyPair.Generate();
        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => EncryptedHttpSession.ConnectAsync(http, otherKey.PublicKey));
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invalid_or_repeated_record_closes_session(bool replay)
    {
        using var http = CreateClient();
        using var handshake = HttpNoiseProtocol.Initiate(_serverKey.PublicKey);
        var initial = new byte[HttpNoiseProtocol.InitialSize];
        handshake.WriteMessage([], initial);
        using var hello = await PostAsync(http, "api/v1/session", initial);
        hello.EnsureSuccessStatusCode();
        var id = new byte[HttpNoiseProtocol.SessionIdSize];
        var (_, _, transport) = handshake.ReadMessage(await hello.Content.ReadAsByteArrayAsync(), id);
        using (transport)
        {
            var request = Login(_user, _loginKey);
            request.RequestId = Guid.NewGuid().ToString("N");
            var record = HttpNoiseProtocol.Encrypt(transport, request);
            var idHex = Convert.ToHexString(id);
            if (replay)
            {
                using var accepted = await PostAsync(http, "api/v1/rpc", record, idHex);
                accepted.EnsureSuccessStatusCode();
            }
            else
            {
                record[^1] ^= 1;
            }

            using var rejected = await PostAsync(http, "api/v1/rpc", record, idHex);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var again = await PostAsync(http, "api/v1/rpc", record, idHex);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        }
    }

    private HttpClient CreateClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri(_factory.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single()),
        AllowAutoRedirect = false
    });

    private static PackageRequest Login(Guid user, byte[] key) => new()
    {
        UserLogin = new UserLoginRequest { UserId = user.ToString("D"), LoginKey = ByteString.CopyFrom(key) }
    };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, byte[] body, string? id = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new(HttpNoiseProtocol.MediaType);
        if (id is not null) request.Headers.Add(HttpNoiseProtocol.SessionHeader, id);
        return await http.SendAsync(request);
    }
}
