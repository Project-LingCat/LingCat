namespace LingCat.Core.Time;

/// <summary>
/// 基于系统时间的 <see cref="IClock"/> 默认实现。
/// </summary>
public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();

    private SystemClock()
    {
    }

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
