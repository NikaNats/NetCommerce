using Microsoft.EntityFrameworkCore;
using NetCommerce.Kernel.Core.Results;
using Npgsql;

namespace NetCommerce.Ordering.Infrastructure.Handlers;

internal static class OrderHandlerHelpers
{
    /// <summary>
    ///     Runs a domain operation and turns its guard exceptions into client errors:
    ///     bad input becomes a validation failure, a wrong order state a conflict.
    /// </summary>
    public static Result TryApply(Action operation)
    {
        try
        {
            operation();
            return Result.Success();
        }
        catch (ArgumentException ex)
        {
            return Result.Failure(Error.Validation(ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            return Result.Failure(Error.Conflict(ex.Message));
        }
    }

    public static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
