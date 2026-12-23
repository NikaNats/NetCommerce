#nullable enable
namespace NetCommerce.Kernel.Core.Results;

/// <summary>
///     Represents the result of an operation that can succeed or fail.
///     Used for explicit error handling without exceptions.
/// </summary>
public class Result(bool isSuccess, Error error)
{
    public bool IsSuccess { get; } = isSuccess;
    public bool IsFailure => !IsSuccess;
    public Error Error { get; } = error;

    public static Result Success() => new(true, Error.None);
    public static Result Failure(Error error) => new(false, error);

    public static Result<TValue> Success<TValue>(TValue value)
    {
        return new Result<TValue>(value, true, Error.None);
    }

    public static Result<TValue> Failure<TValue>(Error error)
    {
        return new Result<TValue>(default, false, error);
    }
}

/// <summary>
///     Represents the result of an operation that returns a value.
/// </summary>
public class Result<TValue>(TValue? value, bool isSuccess, Error error)
    : Result(isSuccess, error)
{
    private readonly TValue? _value = value;

    public TValue Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot access Value of a failure result. Error: {Error.Description}");

    public static implicit operator Result<TValue>(TValue value) => new(value, true, Error.None);
}

/// <summary>
///     Represents an error with code and description.
/// </summary>
public sealed record Error(string Code, string Description, int StatusCode = 500)
{
    public static readonly Error None = new(string.Empty, string.Empty, 200);
    public static readonly Error NullValue = new("Error.NullValue", "The specified result value is null", 422);

    public static Error NotFound(string entityName, object id)
    {
        return new Error($"{entityName}.NotFound", $"{entityName} with id '{id}' was not found", 404);
    }

    public static Error Validation(string description)
    {
        return new Error("Validation.Error", description, 422);
    }

    public static Error Conflict(string description)
    {
        return new Error("Conflict.Error", description, 409);
    }

    public static Error Unauthorized(string description = "Unauthorized access")
    {
        return new Error("Unauthorized.Error", description, 401);
    }

    public static Error Forbidden(string description = "Access forbidden")
    {
        return new Error("Forbidden.Error", description, 403);
    }

    public static Error Failure(string code, string description)
    {
        return new Error(code, description);
    }
}

