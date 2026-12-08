namespace MarqSpec.WheelStrategyDashboard.Core.Wheel;

// reference: REQUIREMENTS.md Glossary; FR-2, FR-3, FR-11;
/// <summary>
/// The Wheel's money math as pure functions, each the formula in the PRD glossary. Money is in dollars unless a
/// name says per share; one contract covers <see cref="SharesPerContract"/> shares.
/// </summary>
public static class WheelMath
{
    /// <summary>Shares one option contract covers.</summary>
    public const int SharesPerContract = 100;

    private const decimal DaysPerYear = 365m;

    /// <summary>The cash a cash-secured put ties up: 100 × strike × contracts.</summary>
    public static decimal Collateral(decimal strike, int contracts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(strike);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contracts);
        return SharesPerContract * strike * contracts;
    }

    /// <summary>Whether a put's collateral fits the cash available: collateral ≤ cash, so an exact fit is listed (FR-2).</summary>
    public static bool FitsBudget(decimal strike, int contracts, decimal cash)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cash);
        return Collateral(strike, contracts) <= cash;
    }

    /// <summary>The dollars a sold option brings in: premium × 100 × contracts − fees; negative when the fees exceed the premium.</summary>
    public static decimal Credit(decimal premiumPerShare, int contracts, decimal fees)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(premiumPerShare);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contracts);
        ArgumentOutOfRangeException.ThrowIfNegative(fees);
        return premiumPerShare * SharesPerContract * contracts - fees;
    }

    /// <summary>The midpoint of bid and ask; null when either is missing, negative or the quote is crossed.</summary>
    public static decimal? Mid(decimal? bid, decimal? ask)
    {
        if (bid is not { } b || ask is not { } a || b < 0m || a < b)
        {
            return null;
        }

        return (b + a) / 2m;
    }

    /// <summary>The bid-ask spread as a percentage of mid ((ask − bid) ÷ mid × 100); null when mid is unknown or zero.</summary>
    public static decimal? SpreadPercent(decimal? bid, decimal? ask)
    {
        if (bid is not { } b || ask is not { } a || Mid(b, a) is not { } mid || mid <= 0m)
        {
            return null;
        }

        return (a - b) / mid * 100m;
    }

    /// <summary>
    /// Annualized return on capital as a fraction (0.12 is 12% a year): premium ÷ capital × 365 ÷ DTE, premium and
    /// capital in dollars. Null when capital or DTE is not positive, since the rate is then undefined.
    /// </summary>
    public static decimal? AnnualizedReturn(decimal premium, decimal capital, int daysToExpiry)
    {
        if (capital <= 0m || daysToExpiry <= 0)
        {
            return null;
        }

        return premium / capital * DaysPerYear / daysToExpiry;
    }

    /// <summary>A cash-secured put's annualized return: its credit net of fees over its collateral.</summary>
    public static decimal? CashSecuredPutAnnualizedReturn(
        decimal premiumPerShare, decimal strike, int contracts, int daysToExpiry, decimal fees) =>
        AnnualizedReturn(Credit(premiumPerShare, contracts, fees), Collateral(strike, contracts), daysToExpiry);

    // reference: ARCHITECTURE.md D-27;
    /// <summary>
    /// A covered call's annualized return: its credit net of fees over the capital the shares tied up when they
    /// were assigned, 100 × assignment strike × contracts, so a cycle's put and calls are measured on one capital.
    /// </summary>
    public static decimal? CoveredCallAnnualizedReturn(
        decimal premiumPerShare, decimal assignmentStrike, int contracts, int daysToExpiry, decimal fees) =>
        AnnualizedReturn(Credit(premiumPerShare, contracts, fees), Collateral(assignmentStrike, contracts), daysToExpiry);
}
