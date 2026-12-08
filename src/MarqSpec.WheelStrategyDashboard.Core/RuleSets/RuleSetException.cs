namespace MarqSpec.WheelStrategyDashboard.Core.RuleSets;

/// <summary>Why a rule-set request was refused.</summary>
public enum RuleSetFailure
{
    /// <summary>A field is missing or out of bounds; the errors name each one.</summary>
    Validation,

    /// <summary>No version has the id named.</summary>
    NotFound,

    /// <summary>The version named is no longer the newest, or the rule set is archived.</summary>
    Conflict,
}

// reference: CONVENTIONS.md §4;
/// <summary>
/// A rule-set request refused for a reason the caller can act on. The API maps <see cref="RuleSetFailure.Validation"/>
/// to 400 with <see cref="Errors"/> keyed by the request's camelCase field (<c>rules.entry.minDelta</c>),
/// <see cref="RuleSetFailure.NotFound"/> to 404 and <see cref="RuleSetFailure.Conflict"/> to 409.
/// </summary>
public sealed class RuleSetException : Exception
{
    private RuleSetException(RuleSetFailure failure, string message, IReadOnlyDictionary<string, string[]> errors)
        : base(message)
    {
        Failure = failure;
        Errors = errors;
    }

    /// <summary>Which kind of refusal this is.</summary>
    public RuleSetFailure Failure { get; }

    /// <summary>Each refused field and the sentences that say why; empty unless <see cref="Failure"/> is validation.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    /// <summary>A refusal with one sentence or more on each of the fields named.</summary>
    public static RuleSetException Validation(IReadOnlyDictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return new RuleSetException(RuleSetFailure.Validation, "Validation: the request has errors.", errors);
    }

    /// <summary>A refusal of one field.</summary>
    public static RuleSetException Validation(string field, string message) =>
        Validation(new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>A refusal because no version has the id named.</summary>
    public static RuleSetException NotFound() =>
        new(RuleSetFailure.NotFound, "No saved rule set has that id.", new Dictionary<string, string[]>());

    /// <summary>A refusal because the rule set is not in the state the request needs; <paramref name="detail"/> says how.</summary>
    public static RuleSetException Conflict(string detail) =>
        new(RuleSetFailure.Conflict, detail, new Dictionary<string, string[]>());
}
