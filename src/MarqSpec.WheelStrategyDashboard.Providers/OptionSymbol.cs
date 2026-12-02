using System.Globalization;
using System.Text.RegularExpressions;

namespace MarqSpec.WheelStrategyDashboard.Providers;

/// <summary>
/// An OCC option symbol: root, expiry <c>yyMMdd</c>, <c>C</c> or <c>P</c>, and the strike × 1000 in eight digits,
/// e.g. <c>ACME261218P00042500</c> is the 42.50 put expiring 2026-12-18.
/// </summary>
public readonly partial record struct OptionSymbol
{
    private const decimal StrikeScale = 1000m;
    private const decimal MaxEncodedStrike = 99_999_999m;

    private OptionSymbol(string value, string root, DateOnly expiry, OptionRight right, decimal strike)
    {
        Value = value;
        Root = root;
        Expiry = expiry;
        Right = right;
        Strike = strike;
    }

    public string Value { get; }

    /// <summary>The root symbol; usually the underlying, with a digit appended for an adjusted contract.</summary>
    public string Root { get; }

    public DateOnly Expiry { get; }

    public OptionRight Right { get; }

    /// <summary>The strike per share.</summary>
    public decimal Strike { get; }

    public static OptionSymbol Parse(string raw)
    {
        var match = Pattern().Match(raw);
        if (!match.Success
            || !DateOnly.TryParseExact(match.Groups["expiry"].Value, "yyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var expiry))
        {
            throw new FormatException("Validation: not a valid OCC option symbol.");
        }

        var right = match.Groups["right"].Value == "C" ? OptionRight.Call : OptionRight.Put;
        var strike = decimal.Parse(match.Groups["strike"].Value, CultureInfo.InvariantCulture) / StrikeScale;
        return new OptionSymbol(raw, match.Groups["root"].Value, expiry, right, strike);
    }

    public static OptionSymbol Create(Ticker root, DateOnly expiry, OptionRight right, decimal strike)
    {
        var encoded = strike * StrikeScale;
        if (strike <= 0 || encoded > MaxEncodedStrike || encoded != decimal.Truncate(encoded))
        {
            throw new ArgumentOutOfRangeException(nameof(strike), "A strike is positive, below 100,000 and in tenths of a cent.");
        }

        var value = string.Create(CultureInfo.InvariantCulture,
            $"{root.Value}{expiry:yyMMdd}{(right == OptionRight.Call ? 'C' : 'P')}{(long)encoded:D8}");
        return Parse(value);
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^(?<root>[A-Z]{1,6}[0-9]?)(?<expiry>[0-9]{6})(?<right>[CP])(?<strike>[0-9]{8})\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
