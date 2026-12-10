namespace LingCat.Modules.Media.Application;

public enum MediaStatus { Success, InvalidRequest, NotFound, Conflict, Busy }

public sealed record MediaResult(MediaStatus Status, Guid Id = default, long Offset = 0,
    long Size = 0, byte[]? Data = null, string? ContentType = null);

public interface IMediaService
{
    const int ChunkSize = 12 * 1024;
    const long MaxFileSize = 20 * 1024 * 1024;

    Task<MediaResult> BeginAsync(Guid owner, long size, CancellationToken ct);
    Task<MediaResult> WriteAsync(Guid owner, Guid upload, long offset, ReadOnlyMemory<byte> data, CancellationToken ct);
    Task<MediaResult> CompleteAsync(Guid owner, Guid upload, CancellationToken ct);
    Task<MediaResult> ReadAsync(Guid caller, Guid resource, Guid? message, long offset, CancellationToken ct);
    Task<MediaResult> SetAvatarAsync(Guid owner, Guid? resource, CancellationToken ct);
    Task<MediaResult> ReadAvatarAsync(Guid user, Guid? expectedResource, long offset, CancellationToken ct);
}
