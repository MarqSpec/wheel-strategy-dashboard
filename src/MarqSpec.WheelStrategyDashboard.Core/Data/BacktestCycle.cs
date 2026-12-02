namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>One simulated Wheel cycle of a backtest run (FR-15). Ratios are fractions: 0.1 is 10%.</summary>
public sealed class BacktestCycle
{
    /// <summary>The cycle's key.</summary>
    public long Id { get; init; }

    /// <summary>The run that produced the cycle.</summary>
    public long BacktestRunId { get; init; }

    /// <summary>The run that produced the cycle.</summary>
    public BacktestRun? BacktestRun { get; init; }

    /// <summary>The underlying's ticker.</summary>
    public required string Underlying { get; init; }

    /// <summary>The trading day the simulated cycle opened.</summary>
    public DateOnly OpenedOn { get; init; }

    /// <summary>The trading day it closed; null when it was still open at the end of the run.</summary>
    public DateOnly? ClosedOn { get; init; }

    /// <summary>The cash the cycle secured.</summary>
    public decimal Collateral { get; init; }

    /// <summary>All premium collected in the cycle, net of buy-backs and fees.</summary>
    public decimal PremiumCollected { get; init; }

    /// <summary>The dividends credited on the cycle's shares.</summary>
    public decimal Dividends { get; init; }

    /// <summary>Net premium, dividends and the shares' gain or loss; null when the cycle was still open at the end of the run.</summary>
    public decimal? RealizedPnl { get; init; }

    /// <summary>The cycle's realized P&amp;L over its collateral, as a fraction; null when it was still open at the end of the run.</summary>
    public decimal? RealizedReturn { get; init; }

    /// <summary>The cycle's simulated legs and their outcomes, as a JSON document.</summary>
    public required string LegsJson { get; init; }
}
