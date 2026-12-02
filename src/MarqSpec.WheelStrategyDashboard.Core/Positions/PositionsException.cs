namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

/// <summary>Why a positions request was refused.</summary>
public enum PositionsFailure
{
    /// <summary>The request is not one the cycle can take; the errors name the fields.</summary>
    Validation,

    /// <summary>The cycle, leg, rule set or scan candidate named does not exist.</summary>
    NotFound,
}

// reference: CONVENTIONS.md §4;
/// <summary>
/// A positions request refused for a reason the caller can act on. The API maps <see cref="PositionsFailure.Validation"/>
/// to 400 with <see cref="Errors"/> keyed by the request's camelCase field names, and
/// <see cref="PositionsFailure.NotFound"/> to 404.
/// </summary>
public sealed class PositionsException : Exception
{
    private PositionsException(PositionsFailure failure, string message, IReadOnlyDictionary<string, string[]> errors)
        : base(message)
    {
        Failure = failure;
        Errors = errors;
    }

    /// <summary>Which kind of refusal this is.</summary>
    public PositionsFailure Failure { get; }

    /// <summary>Each refused field and the sentences that say why; empty for a not-found.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    /// <summary>A refusal with one sentence or more on each of the fields named.</summary>
    public static PositionsException Validation(IReadOnlyDictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return new PositionsException(PositionsFailure.Validation, "Validation: the request has errors.", errors);
    }

    /// <summary>A refusal of one field.</summary>
    public static PositionsException Validation(string field, string message) =>
        Validation(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>A refusal because <paramref name="what"/> does not exist.</summary>
    public static PositionsException NotFound(string what) =>
        new(PositionsFailure.NotFound, $"NotFound: {what}", new Dictionary<string, string[]>());
}
