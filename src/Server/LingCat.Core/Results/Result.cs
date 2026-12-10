namespace LingCat.Core.Results;

/// <summary>
/// 表示一个可能成功或失败的操作结果。
/// </summary>
public class Result
{
    protected Result(bool isSuccess, Error error)
    {
        if (isSuccess && error != Error.None)
        {
            throw new InvalidOperationException("成功的结果不能携带错误。");
        }

        if (!isSuccess && error == Error.None)
        {
            throw new InvalidOperationException("失败的结果必须携带错误。");
        }

        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public Error Error { get; }

    public static Result Success() => new(true, Error.None);

    public static Result Failure(Error error) => new(false, error);

    public static Result<TValue> Success<TValue>(TValue value) => new(value, true, Error.None);

    public static Result<TValue> Failure<TValue>(Error error) => new(default, false, error);
}

/// <summary>
/// 携带成功值的操作结果。
/// </summary>
/// <typeparam name="TValue">成功值的类型。</typeparam>
public sealed class Result<TValue> : Result
{
    private readonly TValue? _value;

    internal Result(TValue? value, bool isSuccess, Error error)
        : base(isSuccess, error)
    {
        _value = value;
    }

    /// <summary>
    /// 成功时返回结果值；失败时抛出 <see cref="InvalidOperationException"/>。
    /// 访问前应先检查 <see cref="Result.IsSuccess"/>。
    /// </summary>
    public TValue Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"无法访问失败结果的值。错误: {Error.Code}");

    public static implicit operator Result<TValue>(TValue value) => Success(value);
}
