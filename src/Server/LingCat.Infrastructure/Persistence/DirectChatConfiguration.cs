using LingCat.Modules.Chat.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LingCat.Infrastructure.Persistence;

internal sealed class DirectChatConfiguration : IEntityTypeConfiguration<DirectChat>
{
    public void Configure(EntityTypeBuilder<DirectChat> builder)
    {
        builder.ToTable("DirectChats", table => table.HasCheckConstraint(
            "CK_DirectChats_ParticipantOrder", "\"UserAId\" <= \"UserBId\""));

        builder.HasKey(chat => chat.ChatId);
        builder.Property(chat => chat.ChatId).ValueGeneratedNever();
        builder.HasIndex(chat => new { chat.UserAId, chat.UserBId }).IsUnique();
        builder.HasOne(chat => chat.Chat)
            .WithOne()
            .HasForeignKey<DirectChat>(chat => chat.ChatId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
