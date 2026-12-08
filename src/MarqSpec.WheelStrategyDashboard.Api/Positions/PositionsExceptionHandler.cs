using MarqSpec.WheelStrategyDashboard.Core.Positions;
using Microsoft.AspNetCore.Diagnostics;

namespace MarqSpec.WheelStrategyDashboard.Api.Positions;

// reference: CONVENTIONS.md §4.3;
/// <summary>
/// The one place a <see cref="PositionsException"/> becomes an RFC 9457 problem: a validation failure (an illegal
/// Wheel transition included, FR-8.2) is 400 with its field errors, a missing record 404.
/// </summary>
public sealed class PositionsExceptionHandler : IExceptionHandler
{
    /// <inheritdoc/>
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is not PositionsException refused)
        {
            return false;
        }

        IResult problem = refused.Failure == PositionsFailure.Validation
            ? TypedResults.ValidationProblem(
                refused.Errors,
                detail: "Validation: correct the fields named and send it again.",
                title: "Validation")
            : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "NotFound", detail: refused.Message);
        await problem.ExecuteAsync(httpContext);
        return true;
    }
}
