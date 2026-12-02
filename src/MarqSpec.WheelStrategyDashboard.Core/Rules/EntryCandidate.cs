namespace MarqSpec.WheelStrategyDashboard.Core.Rules;

/// <summary>
/// The figures the entry rules read from one option. A value the vendor did not give is null and fails its rule:
/// it is never guessed (FR-17).
/// </summary>
/// <param name="DaysToExpiry">Calendar days from the as-of date to expiry.</param>
/// <param name="Delta">The option's delta, signed as the vendor gives it; the rules compare its absolute value.</param>
/// <param name="OpenInterest">Contracts open at the end of the previous session.</param>
/// <param name="Bid">The bid, per share.</param>
/// <param name="Ask">The ask, per share.</param>
public sealed record EntryCandidate(int DaysToExpiry, decimal? Delta, int? OpenInterest, decimal? Bid, decimal? Ask);
