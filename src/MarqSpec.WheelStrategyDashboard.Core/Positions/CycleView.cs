using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Positions;

/// <summary>Whether a cycle is still running.</summary>
public enum CycleState
{
    /// <summary>An option is open or shares are held.</summary>
    Open,

    /// <summary>No option is open and no shares are held.</summary>
    Closed,

    /// <summary>The user marked the cycle void: on record, but counted towards no outcome.</summary>
    Void,
}

// reference: REQUIREMENTS.md UC-2, FR-8, FR-9, FR-10;
/// <summary>A Wheel cycle as the Positions tab shows it. Money is in dollars; prices are per share.</summary>
/// <param name="Id">The cycle's id.</param>
/// <param name="Underlying">The ticker.</param>
/// <param name="State">Open, closed, or void when the user marked the cycle void.</param>
/// <param name="OpenedAt">When the first leg filled.</param>
/// <param name="ClosedAt">When the last leg filled, once the cycle is closed.</param>
/// <param name="RuleSet">The rule set whose cutoffs the cycle is checked against.</param>
/// <param name="ScanCandidate">The scan candidate the cycle came from, if one is linked.</param>
/// <param name="NetPremium">Premium received less buy-backs and every fee.</param>
/// <param name="SharesHeld">Shares held now.</param>
/// <param name="CostBasis">Per share, once shares were assigned.</param>
/// <param name="Breakeven">Per share; see <see cref="CycleSummary.Breakeven"/>.</param>
/// <param name="PutStrike">The strike of the cycle's latest put: the one open, or the one assigned.</param>
/// <param name="OpenOption">The option still open, or null.</param>
/// <param name="Prices">The prices the cycle is shown against; all null for a closed or void cycle.</param>
/// <param name="Cutoffs">Each cutoff of the rule set against the open option; empty when none is open or the cycle is void.</param>
/// <param name="Legs">
/// Every leg, oldest first, void ones included and flagged; the cycle's state and money count only the others.
/// </param>
/// <param name="Realized">The outcome, once the cycle is closed; null for a void cycle.</param>
/// <param name="VoidedAt">When the user marked the cycle void; null while it counts.</param>
/// <param name="VoidReason">Why, if the user said.</param>
public sealed record CycleView(
    long Id,
    string Underlying,
    CycleState State,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    RuleSetView RuleSet,
    ScanLinkView? ScanCandidate,
    decimal NetPremium,
    int SharesHeld,
    decimal? CostBasis,
    decimal? Breakeven,
    decimal? PutStrike,
    OpenOptionView? OpenOption,
    CyclePrices Prices,
    IReadOnlyList<CutoffView> Cutoffs,
    IReadOnlyList<LegView> Legs,
    RealizedView? Realized,
    DateTimeOffset? VoidedAt = null,
    string? VoidReason = null);

/// <summary>One version of a saved rule set (D-30).</summary>
/// <param name="Id">The version's id: what a cycle, a scan and a backtest name.</param>
/// <param name="SetId">The rule set it is a version of, shared by all its versions.</param>
/// <param name="Version">Which version it is, from 1.</param>
/// <param name="Name">Its name.</param>
/// <param name="Rules">Its entry rules and four cutoffs.</param>
/// <param name="CreatedAt">When the version was saved, UTC.</param>
/// <param name="ArchivedAt">When the rule set was archived, UTC, on its newest version; null otherwise.</param>
public sealed record RuleSetView(
    long Id, long SetId, int Version, string Name, RuleSet Rules, DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt)
{
    /// <summary>The view of a stored version.</summary>
    public static RuleSetView Of(SavedRuleSet saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return new RuleSetView(saved.Id, saved.SetId, saved.Version, saved.Name, saved.Rules, saved.CreatedAt, saved.ArchivedAt);
    }
}

/// <summary>The scan candidate a cycle came from.</summary>
/// <param name="Id">The candidate's id.</param>
/// <param name="QuotedAt">When the candidate's prices were quoted.</param>
/// <param name="UnderlyingPrice">The underlying's price in that scan.</param>
public sealed record ScanLinkView(long Id, DateTimeOffset QuotedAt, decimal UnderlyingPrice);

/// <summary>The option still open.</summary>
/// <param name="DaysToExpiry">Calendar days from today, New York time, to expiry.</param>
public sealed record OpenOptionView(
    OptionRight Right, decimal Strike, DateOnly Expiry, int Contracts, decimal PremiumPerShare, int DaysToExpiry);

/// <summary>One cutoff of the rule set against the open option.</summary>
/// <param name="Kind">Which cutoff.</param>
/// <param name="Enabled">False when the rule set turns it off.</param>
/// <param name="Level">
/// Where it fires: an option price for the profit-take and the stop-loss, days to expiry for the roll, the strike
/// for strike tested; null when it has none.
/// </param>
/// <param name="Current">The value now on the same scale; null when it could not be read.</param>
/// <param name="Hit">True once it has fired; null when the price it needs could not be read.</param>
/// <param name="FiresOn">For the days-to-expiry roll, the date it fires; null for the others.</param>
public sealed record CutoffView(CutoffKind Kind, bool Enabled, decimal? Level, decimal? Current, bool? Hit, DateOnly? FiresOn);

/// <summary>One leg as recorded, with the terms it settled filled in.</summary>
/// <param name="Net">The cash the leg moved: premium in; buy-backs, shares bought and fees out.</param>
/// <param name="ReplacesLegId">The leg that opened the option this leg settles; null for a sale.</param>
/// <param name="VoidedAt">When the user marked the leg void; a void leg's terms and net are as it was recorded.</param>
/// <param name="VoidReason">Why, if the user said.</param>
/// <param name="Early">
/// True for an assignment or called away filled, New York time, before the expiry of the option it settled: an early
/// assignment, accepted and marked.
/// </param>
public sealed record LegView(
    long Id,
    LegKind Kind,
    DateTimeOffset FilledAt,
    OptionRight Right,
    decimal Strike,
    DateOnly Expiry,
    int Contracts,
    decimal PremiumPerShare,
    decimal BuyBackPerShare,
    decimal Fees,
    decimal Net,
    long? ReplacesLegId,
    DateTimeOffset? VoidedAt = null,
    string? VoidReason = null,
    bool Early = false);

/// <summary>A leg's terms just before it changed.</summary>
/// <param name="Change">What changed it: the user edited, voided or restored the leg, or another leg of the cycle (adjusted).</param>
/// <param name="ChangedAt">When.</param>
/// <param name="Reason">The reason given for a void.</param>
public sealed record LegRevisionView(
    long Id,
    LegChange Change,
    DateTimeOffset ChangedAt,
    string? Reason,
    LegKind Kind,
    DateTimeOffset FilledAt,
    OptionRight Right,
    decimal Strike,
    DateOnly Expiry,
    int Contracts,
    decimal PremiumPerShare,
    decimal BuyBackPerShare,
    decimal Fees);

/// <summary>One void or restore of a cycle.</summary>
/// <param name="Change">What the user did: voided or restored the cycle.</param>
/// <param name="ChangedAt">When.</param>
/// <param name="Reason">The void's reason: the one given for a void, or the one a restore lifted; null when none was given.</param>
public sealed record CycleRevisionView(long Id, CycleChange Change, DateTimeOffset ChangedAt, string? Reason);

/// <summary>A closed cycle's outcome.</summary>
/// <param name="Profit">Net premium plus shares sold less shares bought.</param>
/// <param name="Capital">The collateral of the cycle's cash-secured put.</param>
/// <param name="Return">Profit over capital, as a fraction.</param>
/// <param name="AnnualizedReturn">The return over 365 days, as a fraction; null when the cycle closed the day it opened.</param>
/// <param name="DaysHeld">Calendar days from the first leg to the last, New York time.</param>
/// <param name="ClosedBy">The kind of the last leg: expiry, buy to close, called away or shares sold.</param>
public sealed record RealizedView(decimal Profit, decimal Capital, decimal Return, decimal? AnnualizedReturn, int DaysHeld, LegKind ClosedBy);
