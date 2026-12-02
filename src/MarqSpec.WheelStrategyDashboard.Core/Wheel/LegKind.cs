namespace MarqSpec.WheelStrategyDashboard.Core.Wheel;

/// <summary>One step of a Wheel cycle, as the maintainer trades it.</summary>
public enum LegKind
{
    /// <summary>A cash-secured put sold: the cycle's first leg.</summary>
    SellCashSecuredPut,

    /// <summary>The open option bought back, closing it.</summary>
    BuyToClose,

    /// <summary>The open option bought back and another of the same right sold, in one step.</summary>
    Roll,

    /// <summary>The open option expired worthless.</summary>
    Expire,

    /// <summary>The open put was assigned: the shares were bought at its strike.</summary>
    Assignment,

    /// <summary>A covered call sold against shares held.</summary>
    SellCoveredCall,

    /// <summary>The open call was assigned: the shares were sold at its strike.</summary>
    CalledAway,

    /// <summary>Every share held was sold outright at a price, with no option open: the cycle's last leg.</summary>
    SharesSold,
}
