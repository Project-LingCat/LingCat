namespace LingCat.Core.Entities;

/// <summary>
/// 聚合根基类。聚合根是仓储的最小加载和保存单位。
/// </summary>
/// <typeparam name="TId">主键类型。</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>, IAggregateRoot
    where TId : notnull
{
    protected AggregateRoot()
    {
    }

    protected AggregateRoot(TId id)
        : base(id)
    {
    }
}
