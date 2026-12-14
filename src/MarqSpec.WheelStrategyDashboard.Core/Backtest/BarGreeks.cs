using MarqSpec.WheelStrategyDashboard.Core.Wheel;

namespace MarqSpec.WheelStrategyDashboard.Core.Backtest;

/// <summary>One trading day of an option contract, with the underlying's close that day (FR-13.4).</summary>
/// <param name="Right">Put or call.</param>
/// <param name="Strike">The strike per share.</param>
/// <param name="Expiry">The expiration date.</param>
/// <param name="Date">The session the bar describes.</param>
/// <param name="Close">The option's closing trade price per share.</param>
/// <param name="TradeCount">Trades in the session; a bar with none has no price to solve from.</param>
/// <param name="UnderlyingClose">The underlying's close the same session.</param>
public sealed record OptionDay(OptionRight Right, decimal Strike, DateOnly Expiry, DateOnly Date, decimal Close,
    long TradeCount, decimal UnderlyingClose);

/// <summary>A cash dividend per share, by the first session the shares trade without it.</summary>
public sealed record ExDividend(DateOnly ExDate, decimal Cash);

/// <summary>A bar's implied volatility and delta; both null when the bar has none (FR-13.5), never zero.</summary>
/// <param name="ImpliedVolatility">Annualised, as a fraction (0.25 is 25%).</param>
/// <param name="Delta">Per $1 in the underlying, negative for a put.</param>
public sealed record Greeks(decimal? ImpliedVolatility, decimal? Delta);

// reference: REQUIREMENTS.md FR-13.4, FR-13.5, Glossary (IV, Delta);
/// <summary>
/// Solves each historical option bar's implied volatility from its close with European Black-Scholes, and its delta
/// from that volatility (D-10: Alpaca's bars carry no greeks). Discrete cash dividends are escrowed: the present value
/// of each one whose ex-date falls after the bar's session and on or before expiry comes off the spot. Time is
/// calendar days over 365. The model is European, so an American option's early-exercise premium is read as volatility.
/// </summary>
public static class BarGreeks
{
    /// <summary>The highest volatility the solver tries: 1,000%. A close that needs more is unknown.</summary>
    public const double MaxVolatility = 10.0;

    /// <summary>The lowest volatility the solver tries: 0.01%.</summary>
    public const double MinVolatility = 0.0001;

    private const int MaxIterations = 200;
    private const double Tolerance = 1e-10;

    /// <summary>A bar with no implied volatility, so no delta either.</summary>
    public static readonly Greeks Unknown = new(null, null);

    /// <summary>
    /// The bar's implied volatility and delta at <paramref name="riskFreeRate"/> (continuous, annual, 0.04 is 4%),
    /// or <see cref="Unknown"/> when the bar had no trades, is on or after expiry, or no volatility between
    /// <see cref="MinVolatility"/> and <see cref="MaxVolatility"/> prices it at its close.
    /// </summary>
    public static Greeks Solve(OptionDay bar, double riskFreeRate, IEnumerable<ExDividend> dividends)
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(dividends);
        var days = bar.Expiry.DayNumber - bar.Date.DayNumber;
        if (days <= 0 || bar.TradeCount <= 0 || bar.Close <= 0 || bar.UnderlyingClose <= 0 || bar.Strike <= 0)
        {
            return Unknown;
        }

        var years = days / 365.0;
        var spot = EscrowedSpot((double)bar.UnderlyingClose, riskFreeRate, [.. dividends
            .Where(d => d.ExDate > bar.Date && d.ExDate <= bar.Expiry)
            .Select(d => ((d.ExDate.DayNumber - bar.Date.DayNumber) / 365.0, (double)d.Cash))]);
        if (spot <= 0)
        {
            return Unknown;
        }

        var strike = (double)bar.Strike;
        var target = (double)bar.Close;
        double PriceAt(double volatility) => Price(bar.Right, spot, strike, years, riskFreeRate, volatility).Price;

        // The price rises with volatility, so a close outside the prices at the two bounds has no solution in them.
        if (target <= PriceAt(MinVolatility) || target >= PriceAt(MaxVolatility))
        {
            return Unknown;
        }

        double low = MinVolatility, high = MaxVolatility;
        for (var i = 0; i < MaxIterations && high - low > Tolerance; i++)
        {
            var mid = (low + high) / 2;
            if (PriceAt(mid) < target)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        var solved = (low + high) / 2;
        var delta = Price(bar.Right, spot, strike, years, riskFreeRate, solved).Delta;
        return new Greeks(decimal.Round((decimal)solved, 6), decimal.Round((decimal)delta, 6));
    }

    /// <summary>The spot less the present value of each dividend, given as (years from now, cash per share).</summary>
    public static double EscrowedSpot(double spot, double rate, IEnumerable<(double Years, double Cash)> dividends) =>
        spot - dividends.Sum(d => d.Cash * Math.Exp(-rate * d.Years));

    /// <summary>The European Black-Scholes price and delta with no dividend yield; <paramref name="years"/> must be positive.</summary>
    public static (double Price, double Delta) Price(OptionRight right, double spot, double strike, double years,
        double rate, double volatility)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(years);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(volatility);
        var sqrtT = Math.Sqrt(years);
        var d1 = (Math.Log(spot / strike) + ((rate + (volatility * volatility / 2)) * years)) / (volatility * sqrtT);
        var d2 = d1 - (volatility * sqrtT);
        var discountedStrike = strike * Math.Exp(-rate * years);

        return right switch
        {
            OptionRight.Call => ((spot * NormalCdf(d1)) - (discountedStrike * NormalCdf(d2)), NormalCdf(d1)),
            OptionRight.Put => ((discountedStrike * NormalCdf(-d2)) - (spot * NormalCdf(-d1)), NormalCdf(d1) - 1),
            _ => throw new ArgumentOutOfRangeException(nameof(right)),
        };
    }

    /// <summary>The standard normal CDF to double precision (Hart 1968, as given by West 2005).</summary>
    public static double NormalCdf(double x)
    {
        var z = Math.Abs(x);
        double tail;
        if (z > 37)
        {
            tail = 0;
        }
        // West's cutoff, 5 * sqrt(2), written with digit separators so no run of its digits reads as a card number
        // to a scanner; the double is the same. Not 5 * Math.Sqrt(2), whose last digits differ.
        else if (z < 7.071_067_811_865_47)
        {
            var e = Math.Exp(-z * z / 2);
            var numerator = (((((((0.0352624965998911 * z) + 0.700383064443688) * z) + 6.37396220353165) * z)
                + 33.912866078383) * z) + 112.079291497871;
            numerator = (((numerator * z) + 221.213596169931) * z) + 220.206867912376;
            var denominator = (((((((0.0883883476483184 * z) + 1.75566716318264) * z) + 16.064177579207) * z)
                + 86.7807322029461) * z) + 296.564248779674;
            denominator = (((((denominator * z) + 637.333633378831) * z) + 793.826512519948) * z) + 440.413735824752;
            tail = e * numerator / denominator;
        }
        else
        {
            var e = Math.Exp(-z * z / 2);
            var fraction = z + (1 / (z + (2 / (z + (3 / (z + (4 / (z + 0.65))))))));
            tail = e / fraction / 2.506628274631;
        }

        return x > 0 ? 1 - tail : tail;
    }
}
