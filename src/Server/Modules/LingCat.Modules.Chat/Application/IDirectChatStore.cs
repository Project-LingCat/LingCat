using LingCat.Modules.Chat.Domain.Entities;

namespace LingCat.Modules.Chat.Application;

public interface IDirectChatStore
{
    Task<DirectChat> GetOrCreateAsync(Guid callerId, Guid peerId, CancellationToken cancellationToken = default);

    Task<DirectChat?> FindForParticipantAsync(Guid chatId, Guid callerId, CancellationToken cancellationToken = default);
}
