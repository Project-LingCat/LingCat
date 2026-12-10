namespace LingCat.Core.ValueObjects;

/// <summary>
/// 值对象基类。值对象没有身份标识，相等性由所有组成属性共同决定。
/// 继承后实现 <see cref="GetEqualityComponents"/> 即可获得正确的相等性语义。
/// </summary>
public abstract class ValueObject : IEquatable<ValueObject>
{
    /// <summary>
    /// 返回参与相等性比较的所有组成属性。
    /// </summary>
    protected abstract IEnumerable<object?> GetEqualityComponents();

    public bool Equals(ValueObject? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return GetType() == other.GetType()
            && GetEqualityComponents().SequenceEqual(other.GetEqualityComponents());
    }

    public override bool Equals(object? obj) =>
        obj is ValueObject other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();

        foreach (var component in GetEqualityComponents())
        {
            hash.Add(component);
        }

        return hash.ToHashCode();
    }

    public static bool operator ==(ValueObject? left, ValueObject? right) =>
        EqualityComparer<ValueObject>.Default.Equals(left, right);

    public static bool operator !=(ValueObject? left, ValueObject? right) =>
        !(left == right);
}
