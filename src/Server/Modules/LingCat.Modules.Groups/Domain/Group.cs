using System.Text;

namespace LingCat.Modules.Groups.Domain;

public sealed record Group(Guid Id, Guid ChatId, Guid OwnerId, string Name)
{
    public static bool IsValidName(string name) => !string.IsNullOrWhiteSpace(name)
        && !name.Any(char.IsControl) && Encoding.UTF8.GetByteCount(name) <= 120;
}

public sealed record GroupMember(Guid GroupId, Guid UserId);
