using System.Collections.Immutable;
using System.Text;

namespace LingCat.Modules.Messaging.Domain;

public enum MessageEntityKind
{
    Bold = 1, Italic = 2, Code = 3, Strikethrough = 4, Spoiler = 5,
    Link = 6, Attachment = 7, UserMention = 8, ChatMention = 9, Reply = 10
}

public sealed record InlineAttachment(Guid ResourceId, string Name);

public sealed record MessageEntity(MessageEntityKind Kind, int Offset, int Length,
    string? Target = null, InlineAttachment? Attachment = null)
{
    public const int MaxCount = 32;
    public const string AttachmentPlaceholder = "[附件]";

    public static bool TryNormalize(string text, IReadOnlyList<MessageEntity> entities,
        out ImmutableArray<MessageEntity> normalized)
    {
        normalized = [];
        if (!Message.IsValidText(text) || entities.Count > MaxCount) return false;

        var sorted = entities.OrderBy(entity => entity.Offset).ToImmutableArray();
        int previousEnd = 0;
        int metadataBytes = 0;
        foreach (var entity in sorted)
        {
            if (entity.Offset < previousEnd || entity.Offset >= text.Length || entity.Length <= 0
                || entity.Length > text.Length - entity.Offset) return false;

            int end = entity.Offset + entity.Length;
            if (char.IsLowSurrogate(text[entity.Offset]) || (end < text.Length && char.IsLowSurrogate(text[end]))) return false;
            if ((entity.Kind == MessageEntityKind.Attachment) != (entity.Attachment is not null)) return false;

            bool valid = entity.Kind switch
            {
                MessageEntityKind.Bold or MessageEntityKind.Italic or MessageEntityKind.Code
                    or MessageEntityKind.Strikethrough or MessageEntityKind.Spoiler => entity.Target is null,
                MessageEntityKind.Link => entity.Target is { Length: <= 1024 } url && !url.Any(char.IsControl)
                    && Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Host.Length > 0
                    && parsed.Scheme is "http" or "https",
                MessageEntityKind.UserMention or MessageEntityKind.ChatMention or MessageEntityKind.Reply =>
                    Guid.TryParseExact(entity.Target, "D", out var id) && id != Guid.Empty,
                MessageEntityKind.Attachment => entity.Target is null && entity.Attachment is { } attachment
                    && attachment.ResourceId != Guid.Empty && !string.IsNullOrWhiteSpace(attachment.Name)
                    && !attachment.Name.Any(char.IsControl) && Encoding.UTF8.GetByteCount(attachment.Name) <= 128
                    && text.AsSpan(entity.Offset, entity.Length).SequenceEqual(AttachmentPlaceholder),
                _ => false
            };
            if (!valid) return false;

            metadataBytes += (entity.Target is { } target ? Encoding.UTF8.GetByteCount(target) : 0)
                + (entity.Attachment is { } file ? Encoding.UTF8.GetByteCount(file.Name) + 36 : 0);
            if (metadataBytes > 2048) return false;
            previousEnd = end;
        }

        normalized = sorted;
        return true;
    }
}
