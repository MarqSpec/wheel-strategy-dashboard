using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-14, NFR-5;
/// <summary>Everything one backtest is run on besides its market data; the same inputs give the same result (NFR-5).</summary>
/// <param name="Tickers">The underlyings to run the Wheel on.</param>
/// <param name="From">The first session of the run.</param>
/// <param name="To">The last session of the run.</param>
/// <param name="StartingCash">The cash budget, in dollars: every put's collateral comes out of it.</param>
/// <param name="Rules">The rule set simulated: the same one Positions and History read (D-11).</param>
/// <param name="Fill">The fill model (D-12).</param>
/// <param name="SpreadPercent">The spread applied around each bar's close, in percent of the close (D-10).</param>
public sealed record BacktestInputs(
    IReadOnlyList<string> Tickers,
    DateOnly From,
    DateOnly To,
    decimal StartingCash,
    RuleSet Rules,
    FillModel Fill,
    decimal SpreadPercent)
{
    /// <summary>Every way the inputs are not valid, as a sentence each; empty when they are valid.</summary>
    public IReadOnlyList<string> Errors()
    {
        var errors = new List<string>();
        if (Tickers is null || Tickers.Count == 0 || Tickers.Any(string.IsNullOrWhiteSpace))
        {
            errors.Add("A run needs at least one ticker, and none may be blank.");
        }

        if (From > To)
        {
            errors.Add("The first date is after the last.");
        }

        if (StartingCash <= 0m)
        {
            errors.Add("The starting cash must be above 0.");
        }

        if (SpreadPercent < 0m)
        {
            errors.Add("The data spread cannot be negative.");
        }

        errors.AddRange(Rules?.Validate() ?? ["A run needs a rule set."]);
        errors.AddRange(Fill?.Errors() ?? ["A run needs a fill model."]);
        return errors;
    }
}

/// <summary>The cached history a run reads: underlying bars, option bars with their solved delta, and dividends.</summary>
/// <param name="Underlying">Each ticker's daily bars; a run's sessions are the days these cover.</param>
/// <param name="Options">Each contract's daily bars; a bar with no delta cannot be sold.</param>
/// <param name="Dividends">Each ticker's cash dividends by ex-date.</param>
public sealed record BacktestMarket(
    IReadOnlyList<BacktestUnderlyingBar> Underlying,
    IReadOnlyList<BacktestOptionBar> Options,
    IReadOnlyList<BacktestDividend> Dividends);
