#nullable enable

namespace NetCommerce.Kernel.Core.Results;

/// <summary>
///     Extension methods for Result type.
/// </summary>
public static class ResultExtensions
{
    public static Result<TOut> Bind<TIn, TOut>(
        this Result<TIn> result,
        Func<TIn, Result<TOut>> func)
    {
        return result.IsSuccess ? func(result.Value) : Result.Failure<TOut>(result.Error);
    }
}
