namespace LingCat.Core.Events;

/// <summary>
/// 领域事件基类，提供事件标识和发生时间的默认实现。
/// </summary>
public abstract record DomainEvent : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();

    public DateTimeOffset OccurredAt { get; } = DateTimeOffset.UtcNow;
}
