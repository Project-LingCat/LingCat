namespace LingCat.Core.Results;

/// <summary>
/// 错误分类，便于在 API 层映射为对应的状态码。
/// </summary>
public enum ErrorType
{
    None = 0,
    Failure = 1,
    Validation = 2,
    NotFound = 3,
    Conflict = 4,
    Unauthorized = 5,
    Forbidden = 6,
    Unexpected = 7
}

/// <summary>
/// 表示一个业务错误。错误使用稳定的 <see cref="Code"/> 标识，消息面向调用方展示。
/// </summary>
/// <param name="Code">机器可读的错误码，例如 <c>chat.not_found</c>。</param>
/// <param name="Message">人类可读的错误描述。</param>
/// <param name="Type">错误分类。</param>
public sealed record Error(string Code, string Message, ErrorType Type = ErrorType.Failure)
{
    /// <summary>
    /// 表示“无错误”，仅用于 <see cref="Result"/> 的成功状态。
    /// </summary>
    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.None);

    public static Error Failure(string code, string message) =>
        new(code, message, ErrorType.Failure);

    public static Error Validation(string code, string message) =>
        new(code, message, ErrorType.Validation);

    public static Error NotFound(string code, string message) =>
        new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message) =>
        new(code, message, ErrorType.Conflict);

    public static Error Unauthorized(string code, string message) =>
        new(code, message, ErrorType.Unauthorized);

    public static Error Forbidden(string code, string message) =>
        new(code, message, ErrorType.Forbidden);

    public static Error Unexpected(string code, string message) =>
        new(code, message, ErrorType.Unexpected);
}
