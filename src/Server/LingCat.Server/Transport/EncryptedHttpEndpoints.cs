using System.Security.Cryptography;

using Google.Protobuf;

using LingCat.Modules.Chat.Application;
using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Modules.Groups.Application;
using LingCat.Modules.Groups.Domain;
using LingCat.Modules.Media.Application;
using LingCat.Modules.Messaging.Application;
using LingCat.Modules.Messaging.Domain;
using LingCat.Protocol;
using LingCat.Protocol.V1;

using DomainEntity = LingCat.Modules.Messaging.Domain.MessageEntity;

namespace LingCat.Server.Transport;

internal static class EncryptedHttpEndpoints
{
    public static void MapEncryptedHttp(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1");
        group.MapPost("/session", OpenAsync);
        group.MapPost("/rpc", DispatchAsync);
    }

    private static async Task<IResult> OpenAsync(HttpContext context, HttpSessions sessions)
    {
        context.Response.Headers.CacheControl = "no-store";
        using var timeout = CreateTimeout(context);
        try
        {
            var initial = await ReadAsync(context, HttpNoiseProtocol.InitialSize, timeout.Token);
            if (initial.Length != HttpNoiseProtocol.InitialSize) return Results.BadRequest();
            var response = sessions.Open(initial);
            return response is null ? Results.StatusCode(503) : Results.Bytes(response, HttpNoiseProtocol.MediaType);
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException or ArgumentException)
        {
            return Results.BadRequest();
        }
        catch (OperationCanceledException)
        {
            return Results.StatusCode(408);
        }
        catch (Exception ex)
        {
            LogFailure(context, ex);
            return Results.StatusCode(500);
        }
    }

    private static async Task<IResult> DispatchAsync(HttpContext context, HttpSessions sessions,
        ConfiguredAccounts accounts, IDirectChatStore chats, IMyChatQuery myChats, IChatMessageStore messages, IMediaService media,
        IGroupStore groups, RealtimeConnections realtime, TimeProvider clock)
    {
        context.Response.Headers.CacheControl = "no-store";
        using var timeout = CreateTimeout(context);
        try
        {
            var ids = context.Request.Headers[HttpNoiseProtocol.SessionHeader];
            if (ids.Count != 1 || ids[0] is not { Length: HttpNoiseProtocol.SessionIdSize * 2 } id)
            {
                return Results.BadRequest();
            }

            var record = await ReadAsync(context, HttpNoiseProtocol.MaxRecordSize, timeout.Token);
            var session = sessions.Acquire(id);
            if (session is null) return Results.StatusCode(409);
            var keep = false;
            try
            {
                var request = HttpNoiseProtocol.Decrypt(session.Transport, record, PackageRequest.Parser);
                var response = await HandleAsync(request, session, accounts, chats, myChats, messages, media, groups, realtime, clock, timeout.Token);
                var reply = HttpNoiseProtocol.Encrypt(session.Transport, response);
                keep = session.RemainingLoginAttempts > 0;
                return Results.Bytes(reply, HttpNoiseProtocol.MediaType);
            }
            finally
            {
                sessions.Release(id, session, keep);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException or InvalidProtocolBufferException)
        {
            return Results.BadRequest();
        }
        catch (OperationCanceledException)
        {
            return Results.StatusCode(408);
        }
        catch (Exception ex)
        {
            LogFailure(context, ex);
            return Results.StatusCode(500);
        }
    }

    private static async Task<PackageResponse> HandleAsync(PackageRequest request, HttpSessions.Session session,
        ConfiguredAccounts accounts, IDirectChatStore chats, IMyChatQuery myChats, IChatMessageStore messages, IMediaService media,
        IGroupStore groups, RealtimeConnections realtime, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var response = new PackageResponse { RequestId = request.RequestId };
        PackageResponse Fail(RpcError error) { response.Error = new ErrorResponse { Code = error }; return response; }

        if (!Guid.TryParseExact(request.RequestId, "N", out _)) return Fail(RpcError.InvalidRequest);
        if (request.UserLogin is { } login)
        {
            if (session.UserId.HasValue) return Fail(RpcError.AlreadyAuthenticated);
            if (!TryId(login.UserId, out var user) || !accounts.Verify(user, login.LoginKey.Span))
            {
                session.RemainingLoginAttempts--;
                return Fail(RpcError.Unauthenticated);
            }

            session.UserId = user;
            session.ExpiresAt = clock.GetUtcNow().AddMinutes(30);
            response.UserLogin = new UserLoginResponse { UserId = user.ToString("D") };
            return response;
        }

        if (session.UserId is not Guid caller) return Fail(RpcError.Unauthenticated);
        if (request.CreateGroup is { } createGroup)
        {
            if (!Group.IsValidName(createGroup.Name.Trim())) return Fail(RpcError.InvalidRequest);
            var group = await groups.CreateAsync(caller, createGroup.Name, cancellationToken);
            response.CreateGroup = new CreateGroupResponse
            {
                GroupId = group.Id.ToString("D"), ChatId = group.ChatId.ToString("D"), Name = group.Name
            };
            return response;
        }

        if (request.AddGroupMember is { } add)
        {
            if (!TryId(add.GroupId, out var groupId) || !TryId(add.UserId, out var memberId)) return Fail(RpcError.InvalidRequest);
            if (!accounts.Contains(memberId) || !await groups.AddMemberAsync(caller, groupId, memberId, cancellationToken))
                return Fail(RpcError.NotFound);
            response.AddGroupMember = new AddGroupMemberResponse();
            return response;
        }

        if (request.GetMyChats is { } list)
        {
            Guid cursor = default;
            if (list.Limit > IMyChatQuery.MaxPageSize || (list.AfterChatId.Length != 0 && !TryId(list.AfterChatId, out cursor)))
                return Fail(RpcError.InvalidRequest);

            var limit = list.Limit == 0 ? IMyChatQuery.MaxPageSize : (int)list.Limit;
            var rows = await myChats.ListAsync(caller, cursor == Guid.Empty ? null : cursor, limit + 1, cancellationToken);
            var page = new GetMyChatsResponse();
            page.Chats.AddRange(rows.Take(limit).Select(ToMyChatInfo));
            if (rows.Count > limit) page.NextAfterChatId = page.Chats[^1].ChatId;
            response.GetMyChats = page;
            return response;
        }

        if (await MediaRpc.HandleAsync(request, response, caller, accounts, media, cancellationToken)) return response;
        if (request.SendChatMessage is { } send)
        {
            if (!TryId(send.ChatId, out var target) || !TryId(send.ClientMessageId, out var clientId)
                || send.Entities.Count > DomainEntity.MaxCount
                || !DomainEntity.TryNormalize(send.Text, send.Entities.Select(ToDomainEntity).ToArray(), out var entities))
                return Fail(RpcError.InvalidRequest);

            var result = await messages.SendAsync(target, caller, clientId, send.Text, entities, cancellationToken);
            if (result.Status == SendMessageStatus.NotFound) return Fail(RpcError.NotFound);
            if (result.Status == SendMessageStatus.Conflict) return Fail(RpcError.Conflict);
            var messageInfo = ToMessageInfo(result.Message!);
            response.SendChatMessage = new SendChatMessageResponse { Message = messageInfo };
            if (result.NewMessageRecipients is { } recipients) realtime.Publish(recipients, messageInfo);
            return response;
        }

        if (request.GetChatMessages is { } read)
        {
            if (!TryId(read.ChatId, out var target) || read.AfterSequence < 0 || read.Limit > IChatMessageStore.MaxPageSize)
                return Fail(RpcError.InvalidRequest);

            var limit = read.Limit == 0 ? IChatMessageStore.MaxPageSize : (int)read.Limit;
            var page = await messages.ReadAsync(target, caller, read.AfterSequence, limit, cancellationToken);
            if (page is null) return Fail(RpcError.NotFound);
            response.GetChatMessages = new GetChatMessagesResponse
            {
                NextAfterSequence = page.NextAfterSequence, HasMore = page.HasMore
            };
            response.GetChatMessages.Messages.AddRange(page.Messages.Select(ToMessageInfo));
            // Rich metadata can fill the transport record before the requested count is reached.
            var result = response.GetChatMessages;
            while (result.Messages.Count > 1 && response.CalculateSize() > HttpNoiseProtocol.MaxRecordSize - HttpNoiseProtocol.TagSize)
            {
                result.Messages.RemoveAt(result.Messages.Count - 1);
                result.NextAfterSequence = result.Messages[^1].Sequence;
                result.HasMore = true;
            }
            return response;
        }

        DirectChat? chat;
        if (request.GetOrCreateDirectChat is { } create && TryId(create.PeerUserId, out var peer))
        {
            if (!accounts.Contains(peer)) return Fail(RpcError.NotFound);
            chat = await chats.GetOrCreateAsync(caller, peer, cancellationToken);
        }
        else if (request.QueryChatInfo is { } get && TryId(get.ChatId, out var chatId))
        {
            chat = await chats.FindForParticipantAsync(chatId, caller, cancellationToken);
        }
        else
        {
            return Fail(RpcError.InvalidRequest);
        }

        if (chat is null) return Fail(RpcError.NotFound);
        var info = new DirectChatInfo
        {
            ChatId = chat.ChatId.ToString("D"), UserAId = chat.UserAId.ToString("D"),
            UserBId = chat.UserBId.ToString("D"), CreatedAtUnixMs = chat.Chat.CreatedAt.ToUnixTimeMilliseconds(),
            LastMessageId = chat.Chat.LastMessageId?.ToString("D") ?? "", LastMessageSequence = chat.Chat.LastMessageSequence,
            LastActivityAtUnixMs = chat.Chat.LastActivityAt.ToUnixTimeMilliseconds()
        };
        if (request.GetOrCreateDirectChat is not null)
        {
            response.GetOrCreateDirectChat = new GetOrCreateDirectChatResponse { Chat = info };
        }
        else
        {
            response.QueryChatInfo = new QueryChatInfoResponse { Chat = info };
        }
        return response;
    }

    private static bool TryId(string text, out Guid id) => Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;

    private static MyChatInfo ToMyChatInfo(MyChatSummary summary)
    {
        var info = new MyChatInfo
        {
            ChatId = summary.ChatId.ToString("D"),
            LastActivityAtUnixMs = summary.LastActivityAt.ToUnixTimeMilliseconds(),
            LastMessageSequence = summary.LastMessageSequence
        };
        if (summary.Details is MyDirectChatDetails direct)
            info.Direct = new MyDirectChatInfo { PeerUserId = direct.PeerUserId.ToString("D") };
        else if (summary.Details is MyGroupChatDetails group)
            info.Group = new MyGroupChatInfo { GroupId = group.GroupId.ToString("D"), Name = group.Name };
        else
            throw new InvalidOperationException("Unsupported conversation type.");
        return info;
    }

    private static DomainEntity ToDomainEntity(Protocol.V1.MessageEntity entity)
    {
        var kind = (MessageEntityKind)(int)entity.Type;
        var target = entity.PayloadCase == Protocol.V1.MessageEntity.PayloadOneofCase.Target ? entity.Target : null;
        LingCat.Modules.Messaging.Domain.InlineAttachment? attachment = null;
        if (entity.Attachment is { } file)
        {
            TryId(file.ResourceId, out var id);
            attachment = new(id, file.Name);
        }

        return new(kind, unchecked((int)entity.Offset), unchecked((int)entity.Length), target, attachment);
    }

    private static ChatMessageInfo ToMessageInfo(Message message)
    {
        var info = new ChatMessageInfo
        {
            MessageId = message.Id.ToString("D"), ChatId = message.ChatId.ToString("D"), SenderId = message.SenderId.ToString("D"),
            ClientMessageId = message.ClientMessageId.ToString("D"), Sequence = message.Sequence, Text = message.Text,
            CreatedAtUnixMs = message.CreatedAt.ToUnixTimeMilliseconds()
        };
        foreach (var entity in message.Entities)
        {
            var wire = new Protocol.V1.MessageEntity
            {
                Type = (MessageEntityType)(int)entity.Kind, Offset = (uint)entity.Offset, Length = (uint)entity.Length
            };
            if (entity.Target is { } target) wire.Target = target;
            if (entity.Attachment is { } file)
                wire.Attachment = new Protocol.V1.InlineAttachment { ResourceId = file.ResourceId.ToString("D"), Name = file.Name };
            info.Entities.Add(wire);
        }
        return info;
    }

    private static void LogFailure(HttpContext context, Exception exception) => context.RequestServices
        .GetRequiredService<ILoggerFactory>().CreateLogger("LingCat.Server.Transport")
        .LogError("Encrypted HTTP request {TraceId} failed: {ExceptionType}", context.TraceIdentifier,
            exception.GetType().FullName);

    private static CancellationTokenSource CreateTimeout(HttpContext context)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return timeout;
    }

    private static Task<byte[]> ReadAsync(HttpContext context, int limit, CancellationToken cancellationToken)
    {
        if (!string.Equals(context.Request.ContentType, HttpNoiseProtocol.MediaType, StringComparison.OrdinalIgnoreCase)
            || context.Request.ContentLength > limit)
        {
            throw new InvalidDataException("Invalid binary HTTP request.");
        }

        return HttpNoiseProtocol.ReadBoundedAsync(context.Request.Body, limit, cancellationToken);
    }
}
