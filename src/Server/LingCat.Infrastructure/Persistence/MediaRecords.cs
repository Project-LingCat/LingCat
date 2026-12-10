using LingCat.Modules.Messaging.Domain;

using Microsoft.EntityFrameworkCore;

namespace LingCat.Infrastructure.Persistence;

internal sealed record MediaBlob(string Sha256, long Size);
internal sealed record MediaResource(Guid Id, Guid OwnerId, string BlobHash);
internal sealed record MessageMediaReference(Guid MessageId, Guid ResourceId);
internal sealed record UserAvatar(Guid UserId, Guid ResourceId, string ContentType);

internal static class MediaRecords
{
    public static void ConfigureMedia(this ModelBuilder model)
    {
        model.Entity<MediaBlob>().ToTable("MediaBlobs").HasKey(blob => blob.Sha256);
        model.Entity<MediaResource>().ToTable("MediaResources").HasKey(resource => resource.Id);
        model.Entity<MediaResource>().HasOne<MediaBlob>().WithMany().HasForeignKey(resource => resource.BlobHash)
            .OnDelete(DeleteBehavior.Restrict);
        model.Entity<MessageMediaReference>().ToTable("MessageMediaReferences")
            .HasKey(reference => new { reference.MessageId, reference.ResourceId });
        model.Entity<MessageMediaReference>().HasOne<Message>().WithMany().HasForeignKey(reference => reference.MessageId);
        model.Entity<MessageMediaReference>().HasOne<MediaResource>().WithMany().HasForeignKey(reference => reference.ResourceId)
            .OnDelete(DeleteBehavior.Restrict);
        model.Entity<UserAvatar>().ToTable("UserAvatars").HasKey(avatar => avatar.UserId);
        model.Entity<UserAvatar>().HasOne<MediaResource>().WithMany().HasForeignKey(avatar => avatar.ResourceId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
