using LingCat.Modules.Groups.Domain;

namespace LingCat.Modules.Groups.Application;

public interface IGroupStore
{
    Task<Group> CreateAsync(Guid owner, string name, CancellationToken ct);
    Task<bool> AddMemberAsync(Guid owner, Guid groupId, Guid user, CancellationToken ct);
}
