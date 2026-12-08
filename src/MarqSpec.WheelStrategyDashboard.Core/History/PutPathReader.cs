using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProviderRight = MarqSpec.WheelStrategyDashboard.Providers.OptionRight;

namespace MarqSpec.WheelStrategyDashboard.Core.History;

// reference: REQUIREMENTS.md FR-12, FR-17, NFR-3;
/// <summary>
/// Reads the daily path of each scanned put once it has expired and the days after it are in: the underlying's bars
/// and the put's own bars from the first scan that showed it to <see cref="SettleDays"/> calendar days past expiry,
/// stored as one <see cref="PutPath"/>. A put is read once; one the provider cannot read now is left for the next
/// pass, and one it returns no bars for is stored empty and read again after <see cref="RetryAfter"/>, up to
/// <see cref="MaxReads"/> reads in all. It reads the market and nothing else (D-8).
/// </summary>
public sealed partial class PutPathReader(
    WheelDbContext db, IMarketDataProvider market, TimeProvider clock, ILogger<PutPathReader> logger,
    BacktestDataLoader? cache = null, BacktestDataSettings? cacheSettings = null)
{
    /// <summary>Calendar days past expiry the path covers, so a cutoff fired near expiry has its following days (about 10 trading days).</summary>
    public const int SettleDays = 16;

    /// <summary>How many times a put whose read came back with no bars is read in all before it is left empty.</summary>
    public const int MaxReads = 3;

    /// <summary>How long after an empty read the put is read again.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromDays(1);

    /// <summary>
    /// Reads up to <paramref name="limit"/> expired puts that are due, earliest expiry first. Returns how many paths
    /// with days were stored and how many puts are still waiting after this pass.
    /// </summary>
    public async Task<(int Read, int Waiting)> ReadDueAsync(int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var now = clock.GetUtcNow();
        var lastExpiry = MarketDate.Of(now).AddDays(-SettleDays);
        var retryBefore = now - RetryAfter;

        // Due: no path yet, or an empty one read fewer than MaxReads times and not since RetryAfter.
        var due = await db.ScanCandidates.AsNoTracking()
            .Where(c => c.Expiry < lastExpiry)
            .Where(c => !db.PutPaths.Any(p => p.Underlying == c.Underlying && p.Expiry == c.Expiry && p.Strike == c.Strike
                && (p.DayCount > 0 || p.Reads >= MaxReads || p.ReadAt > retryBefore)))
            .GroupBy(c => new { c.Underlying, c.Expiry, c.Strike })
            .Select(g => new { g.Key.Underlying, g.Key.Expiry, g.Key.Strike, FirstQuotedAt = g.Min(c => c.QuotedAt) })
            .OrderBy(p => p.Expiry)
            .ThenBy(p => p.Underlying)
            .ThenBy(p => p.Strike)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var bars = new Dictionary<string, IReadOnlyList<DailyBar>>(StringComparer.Ordinal);
        var read = 0;
        var givenUp = 0;
        foreach (var put in due.Take(limit))
        {
            var first = MarketDate.Of(put.FirstQuotedAt);
            var last = put.Expiry.AddDays(SettleDays);
            try
            {
                var days = await ReadAsync(put.Underlying, put.Strike, put.Expiry, first, last, bars, cancellationToken)
                    .ConfigureAwait(false);
                var path = await db.PutPaths
                    .SingleOrDefaultAsync(p => p.Underlying == put.Underlying && p.Expiry == put.Expiry && p.Strike == put.Strike, cancellationToken)
                    .ConfigureAwait(false);
                if (path is null)
                {
                    path = new PutPath { Underlying = put.Underlying, Strike = put.Strike, Expiry = put.Expiry };
                    db.PutPaths.Add(path);
                }

                path.FirstDate = first;
                path.LastDate = last;
                path.Freshness = days.Freshness;
                path.ReadAt = now.ToUniversalTime();
                path.Reads++;
                path.DayCount = days.Days.Count;
                path.DaysJson = HistoryService.Write(days.Days);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                if (days.Days.Count > 0)
                {
                    read++;
                }
                else
                {
                    LogEmpty(logger, path.Reads, MaxReads);
                    if (path.Reads >= MaxReads)
                    {
                        givenUp++;
                    }
                }
            }
            catch (MarketDataException ex)
            {
                // Logged by kind only, never with the vendor's text or a key (NFR-2); the next pass tries again.
                LogNotRead(logger, ex.Kind);
            }
        }

        return (read, due.Count - read - givenUp);
    }

    private async Task<(IReadOnlyList<PathDay> Days, DataFreshness Freshness)> ReadAsync(
        string underlying, decimal strike, DateOnly expiry, DateOnly first, DateOnly last,
        Dictionary<string, IReadOnlyList<DailyBar>> stockByRange, CancellationToken cancellationToken)
    {
        var ticker = Ticker.Parse(underlying);
        var key = $"{underlying}|{first:yyyy-MM-dd}|{last:yyyy-MM-dd}";
        var contract = OptionSymbol.Create(ticker, expiry, ProviderRight.Put, strike);
        if (!stockByRange.TryGetValue(key, out var stock))
        {
            stock = cache is not null && cacheSettings is not null
                ? await cache.ReadDailyBarsAsync(ticker, first, last, cacheSettings.Feed, cancellationToken).ConfigureAwait(false)
                : await market.GetDailyBarsAsync(ticker, first, last, cancellationToken).ConfigureAwait(false);
            stockByRange[key] = stock;
        }

        var option = cache is not null && cacheSettings is not null
            ? await cache.ReadOptionBarsAsync(contract, first, expiry, cacheSettings.Feed, cancellationToken).ConfigureAwait(false)
            : await market.GetOptionBarsAsync(contract, first, expiry, cancellationToken).ConfigureAwait(false);
        var optionClose = option.ToDictionary(b => b.Date, b => b.Close);

        var days = stock
            .Where(b => b.Date >= first && b.Date <= last)
            .OrderBy(b => b.Date)
            .Select(b => new PathDay(b.Date, b.Close, optionClose.TryGetValue(b.Date, out var close) ? close : null))
            .ToList();

        var freshness = stock.Select(b => b.Provenance.Freshness).Concat(option.Select(b => b.Provenance.Freshness))
            .Select(Freshness)
            .DefaultIfEmpty(DataFreshness.Simulated)
            .Max();

        return (days, freshness);
    }

    // Live < Delayed < Simulated, so Max is the least live of the bars.
    private static DataFreshness Freshness(Providers.Freshness freshness) => freshness switch
    {
        Providers.Freshness.Live => DataFreshness.Live,
        Providers.Freshness.Delayed => DataFreshness.Delayed,
        _ => DataFreshness.Simulated,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Put paths: the provider had no bars for a put (read {Reads} of {MaxReads}).")]
    private static partial void LogEmpty(ILogger logger, int reads, int maxReads);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Put paths: a put could not be read ({Kind}); the next pass tries again.")]
    private static partial void LogNotRead(ILogger logger, MarketDataErrorKind kind);
}
