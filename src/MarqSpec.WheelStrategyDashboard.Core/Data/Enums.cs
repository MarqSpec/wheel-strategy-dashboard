namespace MarqSpec.WheelStrategyDashboard.Core.Data;

/// <summary>Where a market value came from (FR-17). Stored as text.</summary>
public enum DataFreshness
{
    Live,
    Delayed,
    Simulated,
}

/// <summary>Where a scan or backtest run stands (FR-4, FR-15). Stored as text.</summary>
public enum RunStatus
{
    Running,
    Complete,

    /// <summary>The run stopped before it covered every ticker, and is shown as partial (FR-4).</summary>
    Partial,
    Cancelled,
    Failed,
}

/// <summary>What started a scan run (FR-4). Stored as text.</summary>
public enum ScanTrigger
{
    Scheduled,
    OnDemand,
}
