using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using CoreRight = MarqSpec.WheelStrategyDashboard.Core.Wheel.OptionRight;
using ProviderRight = MarqSpec.WheelStrategyDashboard.Providers.OptionRight;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-13, D-21;
public sealed partial class BacktestDataLoader
{
    // A load scopes its gap across the loads that match it, so it never carries a contract from a narrower load next to
    // it: a request both loads cover can hold that contract from its first session in the band with no bars after the
    // narrower load ends. This checks every contract the read would return, at the request's rate, and fills the
    // sessions it is missing from its first session in the band to the request's end or its expiry, as a straight load
    // of the request would. The provider is asked only for those bars and, once, the dividends that solve them; the
    // coverage rows are left as they are. True when anything was fetched.
    private async Task<bool> FillCarriedAsync(Ticker ticker, DateOnly from, DateOnly through, int maxDaysToExpiry,
        BacktestDataSettings settings, CancellationToken cancellationToken)
    {
        var feed = settings.Feed;
        var rate = settings.RiskFreeRate;
        var sessions = await db.BacktestUnderlyingBars.AsNoTracking()
            .Where(b => b.Underlying == ticker.Value && b.Feed == feed && b.Date >= from && b.Date <= through)
            .OrderBy(b => b.Date)
            .Select(b => new { b.Date, b.Close })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var closes = sessions.Select(b => (b.Date, b.Close)).ToList();
        var closeOn = sessions.ToDictionary(b => b.Date, b => b.Close);

        // Every stored row names a contract, whatever its rate; only a row at the request's rate, a day with no trade
        // included, counts as loaded for it.
        var rows = await db.BacktestOptionBars.AsNoTracking()
            .Where(b => b.Underlying == ticker.Value && b.Feed == feed && b.Date >= from && b.Date <= through
                && b.Date >= b.Expiry.AddDays(-maxDaysToExpiry))
            .Select(b => new { b.Expiry, b.Right, b.Strike, b.Date, AtRate = b.RiskFreeRate == rate })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var stored = rows.Where(b => b.AtRate).Select(b => (b.Expiry, b.Right, b.Strike, b.Date)).ToHashSet();

        var band = settings.StrikeBandPercent / 100m;
        var missing = new List<((DateOnly Expiry, CoreRight Right, decimal Strike) Contract, List<(DateOnly First, DateOnly Last)> Ranges)>();
        foreach (var contract in rows.Select(b => (b.Expiry, b.Right, b.Strike)).Distinct()
            .OrderBy(c => c.Expiry).ThenBy(c => c.Right).ThenBy(c => c.Strike))
        {
            if (FirstInBand(closes, contract.Strike, contract.Expiry.AddDays(-maxDaysToExpiry), contract.Expiry, band) is not { } inBand)
            {
                continue;
            }

            var ranges = MissingBarRanges(inBand, Min(through, contract.Expiry), closeOn, stored, contract);
            if (ranges.Count > 0)
            {
                missing.Add((contract, ranges));
            }
        }

        if (missing.Count == 0)
        {
            return false;
        }

        // The dividends a straight load of the request would solve with: those going ex up to the latest expiry it lists.
        var actions = await market.GetCorporateActionsAsync(ticker, from, through.AddDays(maxDaysToExpiry), cancellationToken)
            .ConfigureAwait(false);
        var (dividends, _) = await DividendsAsync(ticker, settings, actions, cancellationToken).ConfigureAwait(false);
        var optionBars = new List<BacktestOptionBar>();
        foreach (var ((expiry, right, strike), ranges) in missing)
        {
            var symbol = OptionSymbol.Create(ticker, expiry, right == CoreRight.Put ? ProviderRight.Put : ProviderRight.Call, strike);
            foreach (var (rangeFirst, rangeLast) in ranges)
            {
                optionBars.AddRange(await SolveBarsAsync(ticker, symbol, right, rangeFirst, rangeLast, closeOn, dividends,
                    settings, cancellationToken).ConfigureAwait(false));
            }
        }

        optionBars = optionBars
            .GroupBy(b => (b.Expiry, b.Right, b.Strike, b.Date))
            .Select(g => g.Last())
            .ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync(
            $"""SELECT pg_advisory_xact_lock(hashtext({ticker.Value}))""", cancellationToken).ConfigureAwait(false);
        await InsertOptionBarsAsync(optionBars, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        LogCarried(logger, from, through, missing.Count, optionBars.Count);
        return true;
    }

    // The dividends to solve with: every one stored for the feed, and each announced one not stored yet, summed by its
    // ex date. The announced ones are returned too, so a load can store those that have gone ex in its range.
    private async Task<(List<ExDividend> Solving, List<BacktestDividend> Announced)> DividendsAsync(Ticker ticker,
        BacktestDataSettings settings, CorporateActions actions, CancellationToken cancellationToken)
    {
        var cachedDividends = await db.BacktestDividends.AsNoTracking()
            .Where(d => d.Underlying == ticker.Value && d.Feed == settings.Feed)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var cachedExDates = cachedDividends.Select(d => d.ExDate).ToHashSet();
        var announced = actions.Dividends
            .GroupBy(d => d.ExDate)
            .Where(g => !cachedExDates.Contains(g.Key))
            .Select(g => new BacktestDividend { Underlying = ticker.Value, ExDate = g.Key, Cash = g.Sum(d => d.CashPerShare), Feed = settings.Feed })
            .ToList();
        return (cachedDividends.Concat(announced).Select(d => new ExDividend(d.ExDate, d.Cash)).ToList(), announced);
    }

    // One contract's bars from rangeFirst to rangeLast, each solved at the request's rate on the session's close. A
    // session with a close and no trade is stored too, or the next gap asks for it again.
    private async Task<List<BacktestOptionBar>> SolveBarsAsync(Ticker ticker, OptionSymbol contract, CoreRight right,
        DateOnly rangeFirst, DateOnly rangeLast, Dictionary<DateOnly, decimal> closeOn,
        IReadOnlyList<ExDividend> dividends, BacktestDataSettings settings, CancellationToken cancellationToken)
    {
        var rate = (double)settings.RiskFreeRate;
        var optionBars = new List<BacktestOptionBar>();
        var bars = await market.GetOptionBarsAsync(contract, rangeFirst, rangeLast, cancellationToken).ConfigureAwait(false);
        var traded = new HashSet<DateOnly>();
        foreach (var bar in bars.Where(b => b.Date >= rangeFirst && b.Date <= rangeLast))
        {
            if (!closeOn.TryGetValue(bar.Date, out var underlyingClose))
            {
                continue;
            }

            traded.Add(bar.Date);
            var greeks = BarGreeks.Solve(
                new OptionDay(right, contract.Strike, contract.Expiry, bar.Date, bar.Close, bar.TradeCount, underlyingClose),
                rate, dividends);
            optionBars.Add(new BacktestOptionBar
            {
                Underlying = ticker.Value,
                Expiry = contract.Expiry,
                Right = right,
                Strike = contract.Strike,
                Date = bar.Date,
                Close = bar.Close,
                Volume = bar.Volume,
                TradeCount = bar.TradeCount,
                UnderlyingClose = underlyingClose,
                RiskFreeRate = settings.RiskFreeRate,
                ImpliedVolatility = greeks.ImpliedVolatility,
                Delta = greeks.Delta,
                Freshness = Freshness(bar.Provenance.Freshness),
                Feed = settings.Feed,
            });
        }

        for (var day = rangeFirst; day <= rangeLast; day = day.AddDays(1))
        {
            if (!closeOn.TryGetValue(day, out var underlyingClose) || traded.Contains(day))
            {
                continue;
            }

            optionBars.Add(new BacktestOptionBar
            {
                Underlying = ticker.Value,
                Expiry = contract.Expiry,
                Right = right,
                Strike = contract.Strike,
                Date = day,
                UnderlyingClose = underlyingClose,
                RiskFreeRate = settings.RiskFreeRate,
                Freshness = DataFreshness.Simulated,
                Feed = settings.Feed,
                NoTrade = true,
            });
        }

        return optionBars;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Backtest data: filled {First} to {Last}, {Contracts} carried contracts, {Bars} option bars.")]
    private static partial void LogCarried(ILogger logger, DateOnly first, DateOnly last, int contracts, int bars);
}
