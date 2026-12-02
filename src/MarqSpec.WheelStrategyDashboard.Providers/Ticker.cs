using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace MarqSpec.WheelStrategyDashboard.Providers;

/// <summary>
/// A US stock or ETF symbol: a letter, then up to nine letters, digits or dots (<c>BRK.B</c>), upper-cased.
/// </summary>
public readonly partial record struct Ticker
{
    private Ticker(string value) => Value = value;

    public string Value { get; }

    public static Ticker Parse(string raw) =>
        TryParse(raw, out var ticker) ? ticker : throw new FormatException("Validation: not a valid ticker symbol.");

    public static bool TryParse([NotNullWhen(true)] string? raw, out Ticker ticker)
    {
        var candidate = raw?.Trim().ToUpperInvariant();
        if (candidate is null || !Pattern().IsMatch(candidate))
        {
            ticker = default;
            return false;
        }

        ticker = new Ticker(candidate);
        return true;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[A-Z][A-Z0-9.]{0,9}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
