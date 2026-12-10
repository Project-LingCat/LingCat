using System.Collections.Immutable;
using System.Text.Json;

using LingCat.Modules.Chat.Domain.Entities;
using LingCat.Modules.Messaging.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LingCat.Infrastructure.Persistence;

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> builder)
    {
        builder.ToTable("Messages", table => table.HasCheckConstraint("CK_Messages_Sequence", "\"Sequence\" > 0"));
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Entities)
            .HasConversion(entities => JsonSerializer.Serialize(entities, (JsonSerializerOptions?)null),
                json => JsonSerializer.Deserialize<ImmutableArray<MessageEntity>>(json, (JsonSerializerOptions?)null))
            .HasDefaultValueSql("'[]'");
        builder.HasIndex(message => new { message.ChatId, message.Sequence }).IsUnique();
        builder.HasIndex(message => new { message.ChatId, message.SenderId, message.ClientMessageId }).IsUnique();
        builder.HasOne<Chat>().WithMany().HasForeignKey(message => message.ChatId).OnDelete(DeleteBehavior.Cascade);
    }
}
