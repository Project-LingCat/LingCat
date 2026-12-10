namespace LingCat.Core.Time;

/// <summary>
/// 提供当前时间的抽象，便于测试中控制时间。
/// </summary>
public interface IClock
{
    /// <summary>
    /// 当前 UTC 时间。
    /// </summary>
    DateTimeOffset UtcNow { get; }
}
