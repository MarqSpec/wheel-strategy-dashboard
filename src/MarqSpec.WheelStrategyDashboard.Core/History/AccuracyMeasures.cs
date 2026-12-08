using MarqSpec.WheelStrategyDashboard.Core.Rules;

namespace MarqSpec.WheelStrategyDashboard.Core.History;

/// <summary>A closed cycle linked to the scan candidate it came from, with what the scan showed and what it earned.</summary>
/// <param name="CycleId">The cycle.</param>
/// <param name="Underlying">Its ticker.</param>
/// <param name="OpenedAt">When its put was sold (UTC).</param>
/// <param name="ClosedAt">When it closed (UTC).</param>
/// <param name="ScanCandidateId">The candidate it is linked to.</param>
/// <param name="QuotedAt">When that candidate was quoted (UTC).</param>
/// <param name="ProjectedAnnualizedReturn">The annualized return the scan showed for the put, as a fraction.</param>
/// <param name="ProjectedPremiumPerShare">The premium per share the scan priced the put at: an input of the projection (FR-19).</param>
/// <param name="ProjectedCollateral">The collateral one contract secured in the scan, 100 × strike, in dollars.</param>
/// <param name="ProjectedDte">The days to expiry when the scan showed it.</param>
/// <param name="RealizedAnnualizedReturn">The annualized return the cycle earned on its put's collateral; null when it opened and closed the same day.</param>
/// <param name="Profit">What the cycle earned, in dollars, net of fees.</param>
/// <param name="Capital">The put's collateral, in dollars.</param>
/// <param name="DaysHeld">Calendar days from open to close.</param>
/// <param name="EarlyAssignment">
/// True when a counted assignment or called away of the cycle was filled before its option's expiry.
/// </param>
public sealed record LinkedCycleResult(
    long CycleId,
    string Underlying,
    DateTimeOffset OpenedAt,
    DateTimeOffset ClosedAt,
    long ScanCandidateId,
    DateTimeOffset QuotedAt,
    decimal ProjectedAnnualizedReturn,
    decimal ProjectedPremiumPerShare,
    decimal ProjectedCollateral,
    int ProjectedDte,
    decimal? RealizedAnnualizedReturn,
    decimal Profit,
    decimal Capital,
    int DaysHeld,
    bool EarlyAssignment = false);

/// <summary>Projected against realized return over the closed linked cycles.</summary>
/// <param name="SampleSize">How many cycles.</param>
/// <param name="Thin">True when the sample is under <see cref="AccuracyMeasures.ThinBelow"/>.</param>
/// <param name="Cycles">Each cycle, latest closed first.</param>
public sealed record ProjectedVsRealizedView(int SampleSize, bool Thin, IReadOnlyList<LinkedCycleResult> Cycles);

/// <summary>Puts whose delta at entry fell in [<paramref name="From"/>, <paramref name="To"/>), and how many were assigned at expiry.</summary>
/// <param name="From">The bucket's lowest absolute delta, inclusive.</param>
/// <param name="To">Its highest, exclusive.</param>
/// <param name="Assigned">How many ended below the strike at expiry.</param>
/// <param name="SampleSize">How many puts in the bucket reached a known expiry.</param>
/// <param name="Rate">Assigned ÷ sample size, as a fraction.</param>
/// <param name="Thin">True when the bucket's sample is under <see cref="AccuracyMeasures.ThinBelow"/>.</param>
public sealed record DeltaBucketView(decimal From, decimal To, int Assigned, int SampleSize, decimal Rate, bool Thin);

/// <summary>The assignment rate by delta at entry, of every followed put held to expiry.</summary>
/// <param name="SampleSize">How many puts had both a delta at entry and a known expiry.</param>
/// <param name="Thin">True when that is under <see cref="AccuracyMeasures.ThinBelow"/>.</param>
/// <param name="WithoutDelta">Puts with a known expiry left out because no delta was known at entry.</param>
/// <param name="Buckets">One per 0.05 of absolute delta that holds a put, lowest first.</param>
public sealed record AssignmentCalibrationView(int SampleSize, bool Thin, int WithoutDelta, IReadOnlyList<DeltaBucketView> Buckets);

/// <summary>How many followed puts ended one way.</summary>
/// <param name="Outcome">The end.</param>
/// <param name="Count">How many.</param>
/// <param name="Share">Count ÷ the sample, as a fraction.</param>
public sealed record OutcomeCountView(PutOutcome Outcome, int Count, decimal Share);

/// <summary>How many followed puts a price cutoff ended first.</summary>
public sealed record FirstCutoffCountView(CutoffKind Kind, int Count);

/// <summary>Every scanned put followed forward to expiry.</summary>
/// <param name="Candidates">Stored candidates in the range, counting each scan that showed a put.</param>
/// <param name="Puts">Distinct puts among them: one per underlying, strike and expiry.</param>
/// <param name="NotYetFollowed">Puts not yet expired, or expired and not yet read.</param>
/// <param name="Unknown">Puts read whose path holds no close near expiry.</param>
/// <param name="SampleSize">Puts followed to a known end: the base of each share.</param>
/// <param name="Thin">True when that is under <see cref="AccuracyMeasures.ThinBelow"/>.</param>
/// <param name="Outcomes">Expired worthless, assigned, and a price cutoff first, in that order.</param>
/// <param name="FirstCutoffs">The cutoffs behind the last outcome, by kind.</param>
public sealed record PicksView(
    int Candidates,
    int Puts,
    int NotYetFollowed,
    int Unknown,
    int SampleSize,
    bool Thin,
    IReadOnlyList<OutcomeCountView> Outcomes,
    IReadOnlyList<FirstCutoffCountView> FirstCutoffs);

/// <summary>How often one cutoff fired before expiry, and what the underlying did after.</summary>
/// <param name="Kind">The cutoff.</param>
/// <param name="Fired">How many followed puts it fired on.</param>
/// <param name="SampleSize">How many followed puts it was measured on (<see cref="PutFollowUpResult.Measured"/>): the base of its rate.</param>
/// <param name="Rate">Fired ÷ its sample, as a fraction; null with no sample.</param>
/// <param name="Thin">True when its sample is under <see cref="AccuracyMeasures.ThinBelow"/>.</param>
/// <param name="MedianPriceChange">The median change of the underlying over the following days, as a fraction; null with no value.</param>
/// <param name="PriceChangeSampleSize">How many firings had that many days after them.</param>
/// <param name="PriceChangeThin">True when that is under <see cref="AccuracyMeasures.ThinBelow"/>.</param>
public sealed record CutoffRateView(
    CutoffKind Kind,
    int Fired,
    int SampleSize,
    decimal? Rate,
    bool Thin,
    decimal? MedianPriceChange,
    int PriceChangeSampleSize,
    bool PriceChangeThin);

/// <summary>Each cutoff's hit rate over the followed puts, each over the puts it was measured on.</summary>
/// <param name="SampleSize">Followed puts measured on at least one cutoff.</param>
/// <param name="Thin">True when that is under <see cref="AccuracyMeasures.ThinBelow"/>.</param>
/// <param name="FollowingDays">The trading days the price change is measured over.</param>
/// <param name="Cutoffs">One per cutoff, in <see cref="CutoffKind"/> order, each with its own sample size.</param>
public sealed record CutoffHitRateView(int SampleSize, bool Thin, int FollowingDays, IReadOnlyList<CutoffRateView> Cutoffs);

// reference: REQUIREMENTS.md FR-12, FR-20;
/// <summary>
/// The four accuracy measures as pure functions of what was recorded and what the market did. Every figure carries
/// its sample size and a thin flag below <see cref="ThinBelow"/>; nothing here calls a figure an edge, a grade or a
/// forecast.
/// </summary>
public static class AccuracyMeasures
{
    /// <summary>A sample under this is thin (FR-20).</summary>
    public const int ThinBelow = 20;

    /// <summary>The width of a delta-at-entry bucket.</summary>
    public const decimal BucketWidth = 0.05m;

    /// <summary>Whether a sample of <paramref name="size"/> is thin.</summary>
    public static bool IsThin(int size) => size < ThinBelow;

    /// <summary>Projected against realized return: every closed linked cycle, latest closed first.</summary>
    public static ProjectedVsRealizedView ProjectedVsRealized(IEnumerable<LinkedCycleResult> cycles)
    {
        ArgumentNullException.ThrowIfNull(cycles);
        var rows = cycles.OrderByDescending(c => c.ClosedAt).ThenByDescending(c => c.CycleId).ToList();
        return new ProjectedVsRealizedView(rows.Count, IsThin(rows.Count), rows);
    }

    /// <summary>The assignment rate of each delta-at-entry bucket, over the puts held to a known expiry.</summary>
    public static AssignmentCalibrationView AssignmentCalibration(IEnumerable<(FollowedPut Put, PutFollowUpResult Result)> followed)
    {
        ArgumentNullException.ThrowIfNull(followed);
        var known = followed.Where(f => f.Result.HeldToExpiry != PutOutcome.Unknown).ToList();
        var withDelta = known.Where(f => f.Put.DeltaAtEntry is not null).ToList();

        var buckets = withDelta
            .GroupBy(f => Math.Floor(Math.Abs(f.Put.DeltaAtEntry!.Value) / BucketWidth) * BucketWidth)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var size = g.Count();
                var assigned = g.Count(f => f.Result.HeldToExpiry == PutOutcome.Assigned);
                return new DeltaBucketView(g.Key, g.Key + BucketWidth, assigned, size, (decimal)assigned / size, IsThin(size));
            })
            .ToList();

        return new AssignmentCalibrationView(withDelta.Count, IsThin(withDelta.Count), known.Count - withDelta.Count, buckets);
    }

    /// <summary>
    /// Every scanned put followed forward: <paramref name="candidates"/> stored candidates came to
    /// <paramref name="puts"/> distinct puts, of which <paramref name="followed"/> were read.
    /// </summary>
    public static PicksView Picks(int candidates, int puts, IEnumerable<PutFollowUpResult> followed)
    {
        ArgumentNullException.ThrowIfNull(followed);
        var read = followed.ToList();
        var known = read.Where(r => r.Outcome != PutOutcome.Unknown).ToList();
        var size = known.Count;

        IReadOnlyList<OutcomeCountView> outcomes =
        [
            .. new[] { PutOutcome.ExpiredWorthless, PutOutcome.Assigned, PutOutcome.CutoffFirst }.Select(outcome =>
            {
                var count = known.Count(r => r.Outcome == outcome);
                return new OutcomeCountView(outcome, count, size == 0 ? 0m : (decimal)count / size);
            }),
        ];

        IReadOnlyList<FirstCutoffCountView> firstCutoffs =
        [
            .. known.Where(r => r.FirstCutoff is not null)
                .GroupBy(r => r.FirstCutoff!.Value)
                .OrderBy(g => g.Key)
                .Select(g => new FirstCutoffCountView(g.Key, g.Count())),
        ];

        return new PicksView(candidates, puts, puts - read.Count, read.Count - size, size, IsThin(size), outcomes, firstCutoffs);
    }

    /// <summary>
    /// How often each cutoff fired over the followed puts it was measured on, and the median price change after it did.
    /// </summary>
    public static CutoffHitRateView CutoffHitRate(IEnumerable<PutFollowUpResult> followed, int followingDays)
    {
        ArgumentNullException.ThrowIfNull(followed);
        var measured = followed.Where(r => r.Measured.Count > 0).ToList();

        IReadOnlyList<CutoffRateView> rows =
        [
            .. Enum.GetValues<CutoffKind>().Select(kind =>
            {
                var measuredOn = measured.Where(r => r.Measured.Contains(kind)).ToList();
                var firings = measuredOn.SelectMany(r => r.Firings).Where(f => f.Kind == kind).ToList();
                var changes = firings.Where(f => f.PriceChangeAfter is not null).Select(f => f.PriceChangeAfter!.Value).ToList();
                return new CutoffRateView(
                    kind,
                    firings.Count,
                    measuredOn.Count,
                    measuredOn.Count == 0 ? null : (decimal)firings.Count / measuredOn.Count,
                    IsThin(measuredOn.Count),
                    Median(changes),
                    changes.Count,
                    IsThin(changes.Count));
            }),
        ];

        return new CutoffHitRateView(measured.Count, IsThin(measured.Count), followingDays, rows);
    }

    /// <summary>The median of <paramref name="values"/>: the mean of the middle two when there is an even count; null when empty.</summary>
    public static decimal? Median(IReadOnlyCollection<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }
}
