namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-14.4, D-12;
/// <summary>
/// How the backtest fills a trade (D-12): a sale at mid less a fraction of the spread, a buy-back at mid plus the same
/// fraction, and a commission on every contract sold or bought back. Fills at mid would overstate returns on wide
/// spreads, and fills at bid and ask understate them.
/// </summary>
/// <param name="SpreadFraction">The share of the spread a fill gives up, as a fraction: 0.25 is 25%.</param>
/// <param name="CommissionPerContract">The commission paid on each contract sold or bought back, in dollars.</param>
public sealed record FillModel(decimal SpreadFraction = 0.25m, decimal CommissionPerContract = 0m)
{
    /// <summary>The largest spread fraction: half the spread puts the fill at the bid or the ask.</summary>
    public const decimal MaxSpreadFraction = 0.5m;

    /// <summary>D-12's defaults: 25% of the spread and no commission.</summary>
    public static FillModel Default { get; } = new();

    /// <summary>What a sale fills at, per share: mid − fraction × spread, never below zero.</summary>
    public decimal SellPrice(decimal mid, decimal spread) => Math.Max(0m, mid - SpreadFraction * spread);

    /// <summary>What a buy-back fills at, per share: mid + fraction × spread.</summary>
    public decimal BuyPrice(decimal mid, decimal spread) => mid + SpreadFraction * spread;

    /// <summary>Every way the fill model is not valid, as a sentence each; empty when it is valid.</summary>
    public IReadOnlyList<string> Errors()
    {
        var errors = new List<string>();
        if (SpreadFraction < 0m || SpreadFraction > MaxSpreadFraction)
        {
            errors.Add("The spread fraction must be from 0 to 0.5.");
        }

        if (CommissionPerContract < 0m)
        {
            errors.Add("The commission per contract cannot be negative.");
        }

        return errors;
    }
}
