using Google.Protobuf;

using LingCat.Modules.Media.Application;
using LingCat.Protocol.V1;

namespace LingCat.Server.Transport;

internal static class MediaRpc
{
    public static async Task<bool> HandleAsync(PackageRequest request, PackageResponse response, Guid caller,
        ConfiguredAccounts accounts, IMediaService media, CancellationToken ct)
    {
        MediaResult result;
        bool upload = false;
        switch (request.OperationCase)
        {
            case PackageRequest.OperationOneofCase.BeginMediaUpload:
                upload = true;
                result = await media.BeginAsync(caller, request.BeginMediaUpload.Size, ct);
                break;
            case PackageRequest.OperationOneofCase.WriteMediaChunk:
                upload = true;
                var write = request.WriteMediaChunk;
                result = TryId(write.UploadId, out var writeId)
                    ? await media.WriteAsync(caller, writeId, write.Offset, write.Data.Memory, ct) : Invalid();
                break;
            case PackageRequest.OperationOneofCase.CompleteMediaUpload:
                result = TryId(request.CompleteMediaUpload.UploadId, out var completeId)
                    ? await media.CompleteAsync(caller, completeId, ct) : Invalid();
                break;
            case PackageRequest.OperationOneofCase.ReadMediaChunk:
                var read = request.ReadMediaChunk;
                result = TryId(read.ResourceId, out var resource) && TryOptionalId(read.MessageId, out var message)
                    ? await media.ReadAsync(caller, resource, message, read.Offset, ct) : Invalid();
                break;
            case PackageRequest.OperationOneofCase.SetUserAvatar:
                result = TryOptionalId(request.SetUserAvatar.ResourceId, out var avatar)
                    ? await media.SetAvatarAsync(caller, avatar, ct) : Invalid();
                break;
            case PackageRequest.OperationOneofCase.ReadUserAvatar:
                var photo = request.ReadUserAvatar;
                result = !TryId(photo.UserId, out var user) || !TryOptionalId(photo.ResourceId, out var expected)
                    || (photo.Offset != 0 && expected is null) ? Invalid()
                    : accounts.Contains(user) ? await media.ReadAvatarAsync(user, expected, photo.Offset, ct)
                    : new(MediaStatus.NotFound);
                break;
            default:
                return false;
        }

        if (result.Status == MediaStatus.Success)
        {
            var id = result.Id == Guid.Empty ? "" : result.Id.ToString("D");
            response.Media = new MediaOperationResponse
            {
                UploadId = upload ? id : "", ResourceId = upload ? "" : id,
                NextOffset = result.Offset, Size = result.Size,
                Data = result.Data is { } bytes ? ByteString.CopyFrom(bytes) : ByteString.Empty,
                ContentType = result.ContentType ?? ""
            };
        }
        else
        {
            response.Error = new ErrorResponse { Code = result.Status switch
            {
                MediaStatus.NotFound => RpcError.NotFound, MediaStatus.Conflict => RpcError.Conflict,
                MediaStatus.Busy => RpcError.Busy, _ => RpcError.InvalidRequest
            } };
        }
        return true;
    }

    private static MediaResult Invalid() => new(MediaStatus.InvalidRequest);

    private static bool TryId(string text, out Guid id) => Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;

    private static bool TryOptionalId(string text, out Guid? id)
    {
        id = null;
        if (text.Length == 0) return true;
        if (!TryId(text, out var parsed)) return false;
        id = parsed;
        return true;
    }
}
