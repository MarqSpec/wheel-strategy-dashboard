using MarqSpec.WheelStrategyDashboard.Core.RuleSets;
using Microsoft.AspNetCore.Diagnostics;

namespace MarqSpec.WheelStrategyDashboard.Api.Rules;

// reference: CONVENTIONS.md §4.3;
/// <summary>
/// The one place a <see cref="RuleSetException"/> becomes an RFC 9457 problem: a validation failure is 400 naming each
/// refused field, an unknown id 404, and a write to a version since replaced, or to an archived rule set, 409.
/// </summary>
public sealed class RulesExceptionHandler : IExceptionHandler
{
    /// <inheritdoc/>
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is not RuleSetException refused)
        {
            return false;
        }

        IResult problem = refused.Failure switch
        {
            RuleSetFailure.Validation => TypedResults.ValidationProblem(
                refused.Errors,
                detail: "Validation: correct the fields named and send it again.",
                title: "Validation"),
            RuleSetFailure.NotFound => TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound, title: "NotFound", detail: refused.Message),
            RuleSetFailure.Conflict => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: refused.Message),
            _ => throw new ArgumentOutOfRangeException(nameof(exception), refused.Failure, "Not a rule-set failure."),
        };
        await problem.ExecuteAsync(httpContext);
        return true;
    }
}
