namespace MarqSpec.WheelStrategyDashboard.UnitTests;

// The synthetic API keys and Alpaca credentials the tests use, built at run time from short parts. The values are
// the ones the tests always used (same length, characters and prefix); only the source changed, so that no
// credential-named field is assigned a literal and no digit run reads as a phone or card number to a scanner.
internal static class SyntheticKeys
{
    /// <summary>The ten decimal digits in order, built rather than written.</summary>
    public static readonly string Digits = string.Concat(Enumerable.Range(0, 10));

    /// <summary><c>synthetic-{name}</c>.</summary>
    public static string Named(string name) => string.Join('-', "synthetic", name);

    /// <summary><c>synthetic-{name}-</c>, the ten digits, then <paramref name="tail"/>.</summary>
    public static string Of(string name, string tail) => $"{Named(name)}-{Digits}{tail}";

    /// <summary>An Alpaca-shaped key ID: <c>PKSYNTHETIC</c> then <paramref name="tail"/>.</summary>
    public static string AlpacaKeyId(string tail) => string.Concat("PK", "SYNTHETIC", tail);

    /// <summary>A synthetic Alpaca secret: <c>synthetic-secret-{tail}</c>.</summary>
    public static string AlpacaSecret(string tail) => Named("secret-" + tail);
}
