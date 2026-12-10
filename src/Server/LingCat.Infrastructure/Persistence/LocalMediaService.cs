using System.Security.Cryptography;

using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Modules.Media.Application;
using LingCat.Modules.Messaging.Domain;

using Microsoft.EntityFrameworkCore;

using SkiaSharp;

namespace LingCat.Infrastructure.Persistence;

public sealed class LocalMediaService(IDbContextFactory<LingCatDbContext> contexts, TimeProvider clock, string root)
    : IMediaService
{
    private const int MaxUploads = 64;
    private const int MaxUploadsPerUser = 4;
    private const int MaxAvatarBytes = 2 * 1024 * 1024;
    private const int MaxAvatarDimension = 2048;
    private static readonly TimeSpan UploadLifetime = TimeSpan.FromMinutes(30);
    private readonly string _root = Path.GetFullPath(root);
    private readonly SemaphoreSlim _uploadsGate = new(1, 1);
    private readonly Dictionary<Guid, Upload> _uploads = [];

    public async Task<MediaResult> BeginAsync(Guid owner, long size, CancellationToken ct)
    {
        if (size is <= 0 or > IMediaService.MaxFileSize) return new(MediaStatus.InvalidRequest);
        await _uploadsGate.WaitAsync(ct);
        try
        {
            RemoveExpiredUploads();
            if (_uploads.Count >= MaxUploads || _uploads.Values.Count(upload => upload.Owner == owner) >= MaxUploadsPerUser)
                return new(MediaStatus.Busy);

            Directory.CreateDirectory(Path.Combine(_root, "uploads"));
            var id = Guid.NewGuid();
            using (File.Open(TempPath(id), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            _uploads.Add(id, new Upload(owner, size, clock.GetUtcNow() + UploadLifetime));
            return new(MediaStatus.Success, Id: id, Size: size);
        }
        finally { _uploadsGate.Release(); }
    }

    public async Task<MediaResult> WriteAsync(Guid owner, Guid upload, long offset, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        if (offset < 0 || data.Length is 0 or > IMediaService.ChunkSize) return new(MediaStatus.InvalidRequest);
        await _uploadsGate.WaitAsync(ct);
        try
        {
            if (!TryGetUpload(owner, upload, out var state)) return new(MediaStatus.NotFound);
            if (state.PublishedHash is not null) return new(MediaStatus.Conflict);
            await using var stream = new FileStream(TempPath(upload), FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                bufferSize: 1, FileOptions.Asynchronous);
            var length = stream.Length;
            if (offset > length || data.Length > state.Size - offset) return new(MediaStatus.Conflict);
            stream.Position = offset;
            if (offset < length)
            {
                if (data.Length > length - offset) return new(MediaStatus.Conflict);
                var previous = new byte[data.Length];
                await stream.ReadExactlyAsync(previous, ct);
                if (!data.Span.SequenceEqual(previous)) return new(MediaStatus.Conflict);
            }
            else
            {
                try { await stream.WriteAsync(data, ct); }
                catch
                {
                    stream.SetLength(length);
                    throw;
                }
            }

            state.ExpiresAt = clock.GetUtcNow() + UploadLifetime;
            return new(MediaStatus.Success, Id: upload, Offset: stream.Length, Size: state.Size);
        }
        finally { _uploadsGate.Release(); }
    }

    public async Task<MediaResult> CompleteAsync(Guid owner, Guid upload, CancellationToken ct)
    {
        await _uploadsGate.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var completed = await FindOwnedBlob(db, owner, upload, ct);
            if (completed is not null) return new(MediaStatus.Success, Id: upload, Size: completed.Size);
            if (!TryGetUpload(owner, upload, out var state)) return new(MediaStatus.NotFound);

            string hash;
            if (state.PublishedHash is { } previousHash)
            {
                hash = previousHash;
            }
            else
            {
                var temp = TempPath(upload);
                await using (var file = File.OpenRead(temp))
                {
                    if (file.Length != state.Size) return new(MediaStatus.Conflict);
                    hash = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
                }

                var path = BlobPath(hash);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                try { File.Move(temp, path, overwrite: false); }
                catch (IOException) when (File.Exists(path))
                {
                    if (new FileInfo(path).Length != state.Size) throw;
                    File.Delete(temp);
                }

                state.PublishedHash = hash;
            }

            // The singleton serializes publication in the supported single-instance deployment.
            var blob = await db.Set<MediaBlob>().FindAsync([hash], ct);
            if (blob is null) db.Add(new MediaBlob(hash, state.Size));
            else if (blob.Size != state.Size) throw new InvalidDataException("Media blob size mismatch.");
            db.Add(new MediaResource(upload, owner, hash));
            await db.SaveChangesAsync(ct);
            _uploads.Remove(upload);
            return new(MediaStatus.Success, Id: upload, Size: state.Size);
        }
        finally { _uploadsGate.Release(); }
    }

    public async Task<MediaResult> ReadAsync(Guid caller, Guid resource, Guid? message, long offset, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var blob = await (from item in db.Set<MediaResource>()
            where item.Id == resource && (item.OwnerId == caller || (message != null &&
                (from reference in db.Set<MessageMediaReference>()
                 join msg in db.Messages on reference.MessageId equals msg.Id
                 join chat in db.DirectChats on msg.ChatId equals chat.ChatId
                 where reference.ResourceId == resource && reference.MessageId == message
                     && (chat.UserAId == caller || chat.UserBId == caller)
                 select reference).Any()))
            join stored in db.Set<MediaBlob>() on item.BlobHash equals stored.Sha256
            select stored).SingleOrDefaultAsync(ct);
        return await ReadBlobAsync(blob, resource, offset, "application/octet-stream", ct);
    }

    public async Task<MediaResult> SetAvatarAsync(Guid owner, Guid? resource, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (resource is not Guid id)
        {
            await db.Set<UserAvatar>().Where(avatar => avatar.UserId == owner).ExecuteDeleteAsync(ct);
            return new(MediaStatus.Success);
        }

        var blob = await FindOwnedBlob(db, owner, id, ct);
        if (blob is null) return new(MediaStatus.NotFound);
        var contentType = await ValidateAvatarAsync(blob, ct);
        if (contentType is null) return new(MediaStatus.InvalidRequest);

        var current = db.Set<UserAvatar>().Where(avatar => avatar.UserId == owner);
        Task<int> UpdateAsync() => current.ExecuteUpdateAsync(setters => setters
            .SetProperty(avatar => avatar.ResourceId, id)
            .SetProperty(avatar => avatar.ContentType, contentType), ct);

        if (await UpdateAsync() == 0)
        {
            var inserted = db.Add(new UserAvatar(owner, id, contentType));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // A concurrent first assignment may have inserted the row after our update.
                inserted.State = EntityState.Detached;
                if (await UpdateAsync() == 0) throw;
            }
        }
        return new(MediaStatus.Success, Id: id);
    }

    public async Task<MediaResult> ReadAvatarAsync(Guid user, Guid? expectedResource, long offset, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var avatar = await (from photo in db.Set<UserAvatar>()
            where photo.UserId == user
            join resource in db.Set<MediaResource>() on photo.ResourceId equals resource.Id
            join blob in db.Set<MediaBlob>() on resource.BlobHash equals blob.Sha256
            select new { photo.ResourceId, photo.ContentType, Blob = blob }).SingleOrDefaultAsync(ct);
        if (avatar is null) return new(MediaStatus.NotFound);
        if (expectedResource is Guid id && id != avatar.ResourceId) return new(MediaStatus.Conflict);
        return await ReadBlobAsync(avatar.Blob, avatar.ResourceId, offset, avatar.ContentType, ct);
    }

    private async Task<string?> ValidateAvatarAsync(MediaBlob blob, CancellationToken ct)
    {
        if (blob.Size > MaxAvatarBytes) return null;
        await using var stream = File.OpenRead(BlobPath(blob.Sha256));
        var header = new byte[8];
        if (await stream.ReadAtLeastAsync(header, header.Length, false, ct) != header.Length) return null;
        bool png = header.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        bool jpeg = header[0] == 255 && header[1] == 216 && header[2] == 255;
        if (!png && !jpeg) return null;

        stream.Position = 0;
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat != (png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg)) return null;
        var info = codec.Info;
        if (info.Width is <= 0 or > MaxAvatarDimension || info.Height is <= 0 or > MaxAvatarDimension) return null;
        ct.ThrowIfCancellationRequested();
        using var pixels = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        return codec.GetPixels(pixels.Info, pixels.GetPixels()) == SKCodecResult.Success
            ? png ? "image/png" : "image/jpeg"
            : null;
    }

    private async Task<MediaResult> ReadBlobAsync(MediaBlob? blob, Guid resource, long offset, string contentType, CancellationToken ct)
    {
        if (blob is null) return new(MediaStatus.NotFound);
        if (offset < 0 || offset > blob.Size) return new(MediaStatus.InvalidRequest);
        var data = new byte[(int)Math.Min(IMediaService.ChunkSize, blob.Size - offset)];
        await using var stream = new FileStream(BlobPath(blob.Sha256), FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1, FileOptions.Asynchronous);
        stream.Position = offset;
        await stream.ReadExactlyAsync(data, ct);
        return new(MediaStatus.Success, Id: resource, Offset: offset + data.Length, Size: blob.Size, Data: data,
            ContentType: contentType);
    }

    private static Task<MediaBlob?> FindOwnedBlob(LingCatDbContext db, Guid owner, Guid id, CancellationToken ct) =>
        (from resource in db.Set<MediaResource>() where resource.Id == id && resource.OwnerId == owner
         join blob in db.Set<MediaBlob>() on resource.BlobHash equals blob.Sha256 select blob).SingleOrDefaultAsync(ct);

    private bool TryGetUpload(Guid owner, Guid id, out Upload state)
    {
        RemoveExpiredUploads();
        return _uploads.TryGetValue(id, out state!) && state.Owner == owner;
    }

    private void RemoveExpiredUploads()
    {
        var now = clock.GetUtcNow();
        foreach (var (id, upload) in _uploads)
        {
            if (upload.ExpiresAt > now) continue;
            File.Delete(TempPath(id));
            _uploads.Remove(id);
        }
    }

    private string TempPath(Guid id) => Path.Combine(_root, "uploads", id.ToString("N"));
    private string BlobPath(string hash) => Path.Combine(_root, "blobs", hash[..2], hash);

    private sealed record Upload(Guid Owner, long Size, DateTimeOffset ExpiresAt)
    {
        public DateTimeOffset ExpiresAt { get; set; } = ExpiresAt;
        public string? PublishedHash { get; set; }
    }
}
