using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;

namespace MarqSpec.WheelStrategyDashboard.Api;

// reference: CONVENTIONS.md §4.3;
/// <summary>
/// A request the framework could not bind, such as a body that is not JSON or a value of the wrong type, becomes
/// an RFC 9457 problem with the status the framework chose: a 400 names the field that could not be read (the
/// camelCase JSON path, or <c>body</c> when the JSON itself is broken), so the caller knows a retry cannot help.
/// The value that was sent is never echoed.
/// </summary>
public sealed class BadRequestExceptionHandler : IExceptionHandler
{
    /// <inheritdoc/>
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is not BadHttpRequestException bad)
        {
            return false;
        }

        IResult problem = bad.StatusCode == StatusCodes.Status400BadRequest
            ? TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { [FieldOf(bad)] = [MessageOf(bad)] },
                detail: "Validation: correct the fields named and send it again.",
                title: "Validation")
            : bad.StatusCode == StatusCodes.Status415UnsupportedMediaType
                ? ApiErrors.NotJson()
                : TypedResults.Problem(statusCode: bad.StatusCode, title: "Validation", detail: "Validation: the request cannot be read.");
        await problem.ExecuteAsync(httpContext);
        return true;
    }

    // A value of the wrong type is a JsonException carrying its path; broken JSON wraps the reader's own
    // JsonException, and is the body's fault rather than one field's.
    private static string FieldOf(BadHttpRequestException bad) =>
        bad.InnerException is JsonException { InnerException: not JsonException, Path: { Length: > 2 } path }
        && path.StartsWith("$.", StringComparison.Ordinal)
            ? path[2..]
            : "body";

    private static string MessageOf(BadHttpRequestException bad) =>
        FieldOf(bad) == "body" ? "The request body is not valid JSON." : "The value is not of the type this field takes.";
}
