namespace LingCat.Core.Events;

/// <summary>
/// 领域事件标记接口。领域事件表示业务领域中已经发生的事情。
/// </summary>
public interface IDomainEvent
{
    /// <summary>
    /// 事件唯一标识，用于幂等处理和事件追踪。
    /// </summary>
    Guid EventId { get; }

    /// <summary>
    /// 事件发生时间（UTC）。
    /// </summary>
    DateTimeOffset OccurredAt { get; }
}
