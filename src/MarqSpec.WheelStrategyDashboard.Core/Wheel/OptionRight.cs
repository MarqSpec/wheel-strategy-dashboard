namespace MarqSpec.WheelStrategyDashboard.Core.Wheel;

/// <summary>An option's right: a put, as a cash-secured put sells, or a call, as a covered call sells.</summary>
public enum OptionRight
{
    /// <summary>The right to sell the shares at the strike.</summary>
    Put,

    /// <summary>The right to buy the shares at the strike.</summary>
    Call,
}
