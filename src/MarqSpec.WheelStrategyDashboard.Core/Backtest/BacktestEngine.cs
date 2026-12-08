using System.Globalization;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Rules;
using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

// reference: REQUIREMENTS.md FR-11, FR-14, NFR-5, D-11, D-12;
/// <summary>
/// Replays the whole Wheel over cached daily bars under one <see cref="RuleSet"/> (D-11): a cash-secured put sold
/// under the entry rules, its cutoffs read at each session's close (profit-take, roll at N DTE, roll when the strike is
/// tested, stop), assignment at expiry when in the money, covered calls on the shares, dividends, and called away.
/// It is a pure function of its inputs: the same inputs, in any order, give the same result (NFR-5). It never places
/// an order (D-8); every trade is simulated.
/// </summary>
public static class BacktestEngine
{
    /// <summary>The contracts each trade is for: one per ticker at a time.</summary>
    public const int Contracts = 1;

    /// <summary>The decimal places a return or drawdown is rounded to: those of the <c>numeric(18,6)</c> it is stored as (NFR-4).</summary>
    public const int RatioDecimals = 6;

    // When more than one cutoff fires, the first of these wins.
    private static readonly CutoffKind[] Priority =
        [CutoffKind.StopLoss, CutoffKind.ProfitTake, CutoffKind.StrikeTested, CutoffKind.RollAtDaysToExpiry];

    private static decimal Ratio(decimal value) => Math.Round(value, RatioDecimals, MidpointRounding.ToEven);

    /// <summary>Runs the simulation. Inputs that are not valid are an <see cref="ArgumentException"/> naming each fault.</summary>
    public static BacktestResult Run(BacktestInputs inputs, BacktestMarket market)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(market);
        if (inputs.Errors() is { Count: > 0 } errors)
        {
            throw new ArgumentException("Validation: " + string.Join(" ", errors), nameof(inputs));
        }

        return new Simulation(inputs, market).Run();
    }

    /// <summary>The engine's own assumptions, in plain words, for the run's record (FR-14.6).</summary>
    public static IReadOnlyList<string> Assumptions(FillModel fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        return
        [
            "Assignment happens only at expiry, when the option closes in the money at the underlying's close that session; early assignment is not modelled.",
            string.Create(CultureInfo.InvariantCulture,
                $"A sale fills at mid − {fill.SpreadFraction * 100m:0.##}% of the spread and a buy-back at mid + {fill.SpreadFraction * 100m:0.##}% of the spread, each with a commission of {fill.CommissionPerContract:0.00##} per contract; an expiry, an assignment and a call-away carry none."),
            "One contract per ticker at a time. Tickers are visited in alphabetical order at each session's close, and a ticker trades at most once a session: a roll counts as one trade.",
            "The open-interest entry rule is not applied: the historical bars carry no open interest.",
            "A covered call is chosen by the entry rules alone, whatever the shares' cost basis; the highest annualized premium wins, then the nearer expiry, then the lower strike.",
            "The cutoffs are read at each session's close against the buy-back fill. When more than one fires the stop wins, then the profit-take, then the roll when the strike is tested, then the roll at N days to expiry. A roll sells the best option of the same right that meets the entry rules; when none does, the option is bought back and not replaced.",
            "Cash never goes below what the open puts secure. No option is sold, as a new put, a covered call or a roll's new leg, unless its premium is more than its commission. A new put needs its collateral in the cash its puts do not secure, before its premium is counted; a buy-back is paid from that cash, with a bought-back put's own collateral freed, and when it cannot be paid the option is held and its cutoffs are read again at the next close.",
            "An option with no bar on a session is held through it, valued at its last close.",
            "A dividend is credited in cash on its ex-date for the shares held at the close before it.",
            "Equity is cash, plus shares at the session's close, less open options at their last close (mid).",
        ];
    }

    private sealed class Simulation(BacktestInputs inputs, BacktestMarket market)
    {
        private readonly List<Book> _books = [.. inputs.Tickers.Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(ticker => new Book(ticker, inputs, market))];

        private readonly List<SimulatedCycle> _cycles = [];
        private decimal _cash = inputs.StartingCash;
        private int _assignments;
        private int _calledAway;

        private decimal Reserved => _books.Sum(b => b.Held is { Right: OptionRight.Put } put
            ? WheelMath.Collateral(put.Strike, Contracts)
            : 0m);

        public BacktestResult Run()
        {
            var days = _books.SelectMany(b => b.Closes.Keys).Distinct().Order().ToList();
            var equity = new List<EquityPoint>(days.Count);
            foreach (var day in days)
            {
                foreach (var book in _books)
                {
                    Session(book, day);
                }

                equity.Add(new EquityPoint(day, Equity()));
            }

            foreach (var book in _books.Where(b => b.Cycle is not null))
            {
                _cycles.Add(book.Cycle!.Build(closedOn: null));
            }

            var ending = equity.Count > 0 ? equity[^1].Equity : inputs.StartingCash;
            // Compounded from the exact return, so the annualized figure is not the rounded one raised to a power.
            var exact = (ending - inputs.StartingCash) / inputs.StartingCash;
            var total = Ratio(exact);
            return new BacktestResult(
                [.. _cycles.OrderBy(c => c.OpenedOn).ThenBy(c => c.Underlying, StringComparer.Ordinal)],
                equity,
                ending,
                total,
                Annualized(exact, days),
                MaxDrawdown(equity),
                _assignments,
                _calledAway,
                _cycles.Count(c => c.ClosedOn is not null),
                days.Count,
                days.Count > 0 ? days[0] : null,
                days.Count > 0 ? days[^1] : null,
                Assumptions(inputs.Fill));
        }

        private void Session(Book book, DateOnly day)
        {
            if (!book.Closes.TryGetValue(day, out var close))
            {
                return;
            }

            CreditDividends(book, day);
            var traded = false;
            if (book.Held is { } held)
            {
                if (day >= held.Expiry)
                {
                    // A session missed at expiry settles on the last close at or before it.
                    Settle(book, day, day == held.Expiry ? close : book.LastClose!.Value);
                    traded = true;
                }
                else if (book.Bar(day, held) is { } bar)
                {
                    held.Mark = bar.Close;
                    traded = Manage(book, day, close, bar);
                }
            }

            if (!traded && book.Held is null)
            {
                if (book.Shares == 0)
                {
                    SellPut(book, day, close);
                }
                else
                {
                    SellCall(book, day, close);
                }
            }

            book.LastClose = close;
        }

        private void CreditDividends(Book book, DateOnly day)
        {
            while (book.NextDividend < book.Dividends.Count && book.Dividends[book.NextDividend].ExDate <= day)
            {
                var dividend = book.Dividends[book.NextDividend++];
                if (book.Shares > 0)
                {
                    var amount = dividend.Cash * book.Shares;
                    _cash += amount;
                    book.Cycle!.Dividends += amount;
                }
            }
        }

        private bool Manage(Book book, DateOnly day, decimal close, BacktestOptionBar bar)
        {
            var held = book.Held!;
            var buy = inputs.Fill.BuyPrice(bar.Close, Spread(bar.Close));
            var fired = inputs.Rules.Cutoffs
                .Evaluate(new OpenOption(held.Right, held.Strike, held.Expiry, Contracts, held.Premium), day, close, buy)
                .Fired;
            if (Priority.Where(fired.Contains).Select(kind => (CutoffKind?)kind).FirstOrDefault() is not { } reason)
            {
                return false;
            }

            // Cash never goes below what the puts secure: the buy-back is paid from the cash they do not secure, with
            // the bought-back put's own collateral freed. When that cannot pay for it, the option is held.
            var free = _cash - Reserved;
            if (held.Right == OptionRight.Put)
            {
                free += WheelMath.Collateral(held.Strike, Contracts);
            }

            var debit = buy * WheelMath.SharesPerContract * Contracts + inputs.Fill.CommissionPerContract * Contracts;
            if (debit > free)
            {
                return false;
            }

            if (reason is CutoffKind.StrikeTested or CutoffKind.RollAtDaysToExpiry)
            {
                // A put rolled into needs its collateral in what is left after the buy-back, before its own premium.
                var budget = held.Right == OptionRight.Put ? free - debit : decimal.MaxValue;
                if (Best(book, day, held.Right, budget, exclude: held) is { } next)
                {
                    Roll(book, day, close, buy, reason, next);
                    return true;
                }
            }

            BuyToClose(book, day, close, buy, reason);
            return true;
        }

        private void SellPut(Book book, DateOnly day, decimal close)
        {
            if (Best(book, day, OptionRight.Put, _cash - Reserved, exclude: null) is not { } put)
            {
                return;
            }

            book.Cycle = new CycleBuilder(book.Ticker, day);
            book.Cycle.Collateral = WheelMath.Collateral(put.Bar.Strike, Contracts);
            Sell(book, day, close, put, LegKind.SellCashSecuredPut);
        }

        private void SellCall(Book book, DateOnly day, decimal close)
        {
            if (Best(book, day, OptionRight.Call, decimal.MaxValue, exclude: null) is { } call)
            {
                Sell(book, day, close, call, LegKind.SellCoveredCall);
            }
        }

        private void Sell(Book book, DateOnly day, decimal close, Choice choice, LegKind kind)
        {
            var fees = inputs.Fill.CommissionPerContract * Contracts;
            var credit = choice.Sell * WheelMath.SharesPerContract * Contracts - fees;
            _cash += credit;
            book.Cycle!.NetPremium += credit;
            book.Held = new Held(choice.Bar.Right, choice.Bar.Strike, choice.Bar.Expiry, choice.Sell, choice.Bar.Close);
            book.Cycle.Legs.Add(new SimulatedLeg(day, kind, choice.Bar.Right, choice.Bar.Strike, choice.Bar.Expiry,
                Contracts, choice.Sell, fees, close));
        }

        private void BuyToClose(Book book, DateOnly day, decimal close, decimal buy, CutoffKind reason)
        {
            var held = book.Held!;
            var fees = inputs.Fill.CommissionPerContract * Contracts;
            var debit = buy * WheelMath.SharesPerContract * Contracts + fees;
            _cash -= debit;
            book.Cycle!.NetPremium -= debit;
            book.Cycle.Legs.Add(new SimulatedLeg(day, LegKind.BuyToClose, held.Right, held.Strike, held.Expiry, Contracts,
                buy, fees, close, reason));
            book.Held = null;
            if (held.Right == OptionRight.Put)
            {
                Close(book, day);
            }
        }

        private void Roll(Book book, DateOnly day, decimal close, decimal buy, CutoffKind reason, Choice next)
        {
            var held = book.Held!;
            var fees = 2 * inputs.Fill.CommissionPerContract * Contracts;
            var net = (next.Sell - buy) * WheelMath.SharesPerContract * Contracts - fees;
            _cash += net;
            var cycle = book.Cycle!;
            cycle.NetPremium += net;
            if (held.Right == OptionRight.Put)
            {
                cycle.Collateral = Math.Max(cycle.Collateral, WheelMath.Collateral(next.Bar.Strike, Contracts));
            }

            cycle.Legs.Add(new SimulatedLeg(day, LegKind.Roll, next.Bar.Right, next.Bar.Strike, next.Bar.Expiry, Contracts,
                next.Sell, fees, close, reason, buy, held.Strike, held.Expiry));
            book.Held = new Held(next.Bar.Right, next.Bar.Strike, next.Bar.Expiry, next.Sell, next.Bar.Close);
        }

        private void Settle(Book book, DateOnly day, decimal close)
        {
            var held = book.Held!;
            var cycle = book.Cycle!;
            book.Held = null;
            var shares = WheelMath.SharesPerContract * Contracts;
            if (held.Right == OptionRight.Put && close < held.Strike)
            {
                _cash -= held.Strike * shares;
                book.Shares = shares;
                book.ShareCost = held.Strike;
                _assignments++;
                cycle.Legs.Add(new SimulatedLeg(day, LegKind.Assignment, held.Right, held.Strike, held.Expiry, Contracts,
                    0m, 0m, close));
                return;
            }

            if (held.Right == OptionRight.Call && close > held.Strike)
            {
                _cash += held.Strike * shares;
                cycle.ShareResult += (held.Strike - book.ShareCost) * shares;
                book.Shares = 0;
                _calledAway++;
                cycle.Legs.Add(new SimulatedLeg(day, LegKind.CalledAway, held.Right, held.Strike, held.Expiry, Contracts,
                    0m, 0m, close));
                Close(book, day);
                return;
            }

            cycle.Legs.Add(new SimulatedLeg(day, LegKind.Expire, held.Right, held.Strike, held.Expiry, Contracts, 0m, 0m,
                close));
            if (held.Right == OptionRight.Put)
            {
                Close(book, day);
            }
        }

        private void Close(Book book, DateOnly day)
        {
            _cycles.Add(book.Cycle!.Build(day));
            book.Cycle = null;
        }

        private Choice? Best(Book book, DateOnly day, OptionRight right, decimal budget, Held? exclude)
        {
            if (!book.Options.TryGetValue(day, out var bars))
            {
                return null;
            }

            return bars
                .Where(b => b.Right == right && b.Strike > 0m && b.Close > 0m)
                .Where(b => exclude is null || b.Expiry != exclude.Expiry || b.Strike != exclude.Strike)
                .Select(b => Choose(book, day, b, budget))
                .OfType<Choice>()
                .OrderByDescending(c => c.Annualized)
                .ThenBy(c => c.Bar.Expiry)
                .ThenBy(c => c.Bar.Strike)
                .FirstOrDefault();
        }

        private Choice? Choose(Book book, DateOnly day, BacktestOptionBar bar, decimal budget)
        {
            var dte = bar.Expiry.DayNumber - day.DayNumber;
            var mid = bar.Close;
            var spread = Spread(mid);
            var candidate = new EntryCandidate(dte, bar.Delta, OpenInterest: null, mid - spread / 2m, mid + spread / 2m);
            if (!inputs.Rules.Entry.Check(candidate).Failed.All(rule => rule == EntryRule.OpenInterest))
            {
                return null;
            }

            // A sale must bring in more than its commission costs: one that does not would take its fee out of the cash
            // the puts secure, and cash would go below 0 at assignment. That holds for a put, a call and a roll's new leg.
            var sell = inputs.Fill.SellPrice(mid, spread);
            if ((sell * WheelMath.SharesPerContract - inputs.Fill.CommissionPerContract) * Contracts <= 0m)
            {
                return null;
            }

            decimal? annualized;
            if (bar.Right == OptionRight.Put)
            {
                if (WheelMath.Collateral(bar.Strike, Contracts) > budget)
                {
                    return null;
                }

                annualized = WheelMath.CashSecuredPutAnnualizedReturn(mid, bar.Strike, Contracts, dte, fees: 0m);
            }
            else
            {
                annualized = WheelMath.CoveredCallAnnualizedReturn(mid, book.ShareCost, Contracts, dte, fees: 0m);
            }

            return annualized is { } rate ? new Choice(bar, sell, rate) : null;
        }

        private decimal Spread(decimal mid) => mid * inputs.SpreadPercent / 100m;

        private decimal Equity() => _cash + _books.Sum(b =>
            (b.Shares * (b.LastClose ?? 0m)) - (b.Held is { } held ? held.Mark * WheelMath.SharesPerContract * Contracts : 0m));

        private decimal MaxDrawdown(List<EquityPoint> equity)
        {
            var peak = inputs.StartingCash;
            var worst = 0m;
            foreach (var point in equity)
            {
                peak = Math.Max(peak, point.Equity);
                worst = Math.Max(worst, (peak - point.Equity) / peak);
            }

            return Ratio(worst);
        }

        private static decimal? Annualized(decimal total, List<DateOnly> days)
        {
            if (days.Count < 2 || 1m + total <= 0m)
            {
                return null;
            }

            var span = days[^1].DayNumber - days[0].DayNumber;
            return Ratio((decimal)(Math.Pow((double)(1m + total), 365d / span) - 1d));
        }
    }

    private sealed record Choice(BacktestOptionBar Bar, decimal Sell, decimal Annualized);

    private sealed class Held(OptionRight right, decimal strike, DateOnly expiry, decimal premium, decimal mark)
    {
        public OptionRight Right { get; } = right;

        public decimal Strike { get; } = strike;

        public DateOnly Expiry { get; } = expiry;

        public decimal Premium { get; } = premium;

        public decimal Mark { get; set; } = mark;
    }

    private sealed class Book
    {
        private readonly Dictionary<(DateOnly Date, OptionRight Right, DateOnly Expiry, decimal Strike), BacktestOptionBar> _bars = [];

        public Book(string ticker, BacktestInputs inputs, BacktestMarket market)
        {
            Ticker = ticker;
            // Where the market holds two bars for one key, the lower close, and for an option the higher volume first,
            // is read, so the result does not depend on the order they come in (NFR-5).
            Closes = market.Underlying
                .Where(b => b.Underlying == ticker && b.Date >= inputs.From && b.Date <= inputs.To)
                .GroupBy(b => b.Date)
                .ToDictionary(g => g.Key, g => g.Min(b => b.Close));
            foreach (var bar in market.Options
                .Where(b => b.Underlying == ticker && b.Date >= inputs.From && b.Date <= inputs.To)
                .OrderBy(b => b.Date).ThenBy(b => b.Right).ThenBy(b => b.Expiry).ThenBy(b => b.Strike)
                .ThenByDescending(b => b.Volume).ThenBy(b => b.Close))
            {
                _bars.TryAdd((bar.Date, bar.Right, bar.Expiry, bar.Strike), bar);
            }

            Options = _bars.Values.GroupBy(b => b.Date).ToDictionary(g => g.Key, g => g.ToList());
            Dividends = [.. market.Dividends.Where(d => d.Underlying == ticker).OrderBy(d => d.ExDate)];
        }

        public string Ticker { get; }

        public Dictionary<DateOnly, decimal> Closes { get; }

        public Dictionary<DateOnly, List<BacktestOptionBar>> Options { get; }

        public List<BacktestDividend> Dividends { get; }

        public int NextDividend { get; set; }

        public Held? Held { get; set; }

        public CycleBuilder? Cycle { get; set; }

        public int Shares { get; set; }

        public decimal ShareCost { get; set; }

        public decimal? LastClose { get; set; }

        public BacktestOptionBar? Bar(DateOnly day, Held held) =>
            _bars.GetValueOrDefault((day, held.Right, held.Expiry, held.Strike));
    }

    private sealed class CycleBuilder(string underlying, DateOnly openedOn)
    {
        public List<SimulatedLeg> Legs { get; } = [];

        public decimal Collateral { get; set; }

        public decimal NetPremium { get; set; }

        public decimal Dividends { get; set; }

        public decimal ShareResult { get; set; }

        public SimulatedCycle Build(DateOnly? closedOn)
        {
            decimal? pnl = closedOn is null ? null : NetPremium + Dividends + ShareResult;
            return new SimulatedCycle(underlying, openedOn, closedOn, Collateral, NetPremium, Dividends, pnl,
                pnl is { } realized ? Ratio(realized / Collateral) : null, [.. Legs]);
        }
    }
}
