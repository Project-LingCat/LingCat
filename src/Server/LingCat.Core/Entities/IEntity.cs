namespace LingCat.Core.Entities;

/// <summary>
/// 实体的非泛型标记接口，便于框架在不关心具体主键类型时识别实体。
/// </summary>
public interface IEntity
{
}

/// <summary>
/// 带有主键的实体。
/// </summary>
/// <typeparam name="TId">主键类型。</typeparam>
public interface IEntity<out TId> : IEntity
{
    TId Id { get; }
}
