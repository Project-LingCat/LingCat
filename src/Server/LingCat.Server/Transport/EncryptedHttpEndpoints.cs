using System.Security.Cryptography;

using Google.Protobuf;

using LingCat.Modules.Chat.Application;
using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Protocol;
using LingCat.Protocol.V1;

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
        ConfiguredAccounts accounts, IDirectChatStore chats, TimeProvider clock)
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
                var response = await HandleAsync(request, session, accounts, chats, clock, timeout.Token);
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
        ConfiguredAccounts accounts, IDirectChatStore chats, TimeProvider clock, CancellationToken cancellationToken)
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
            UserBId = chat.UserBId.ToString("D"), CreatedAtUnixMs = chat.Chat.CreatedAt.ToUnixTimeMilliseconds()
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
