namespace MarqSpec.WheelStrategyDashboard.Providers.Synthetic;

/// <summary>European Black-Scholes-Merton price and delta, used to give the synthetic chain coherent prices.</summary>
// reference: REQUIREMENTS.md Glossary (Delta, IV)
internal static class BlackScholes
{
    public static (double Price, double Delta) Price(OptionRight right, double spot, double strike, double years,
        double rate, double dividendYield, double volatility)
    {
        if (years <= 0 || volatility <= 0)
        {
            var intrinsic = right == OptionRight.Call ? Math.Max(spot - strike, 0) : Math.Max(strike - spot, 0);
            var atExpiryDelta = intrinsic > 0 ? (right == OptionRight.Call ? 1d : -1d) : 0d;
            return (intrinsic, atExpiryDelta);
        }

        var sqrtT = Math.Sqrt(years);
        var d1 = (Math.Log(spot / strike) + ((rate - dividendYield + (volatility * volatility / 2)) * years))
            / (volatility * sqrtT);
        var d2 = d1 - (volatility * sqrtT);
        var spotDiscount = Math.Exp(-dividendYield * years);
        var strikeDiscount = Math.Exp(-rate * years);

        return right switch
        {
            OptionRight.Call => ((spot * spotDiscount * Cdf(d1)) - (strike * strikeDiscount * Cdf(d2)),
                spotDiscount * Cdf(d1)),
            OptionRight.Put => ((strike * strikeDiscount * Cdf(-d2)) - (spot * spotDiscount * Cdf(-d1)),
                spotDiscount * (Cdf(d1) - 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(right)),
        };
    }

    // Standard normal CDF via erf (Abramowitz & Stegun 7.1.26, |error| < 1.5e-7).
    private static double Cdf(double x)
    {
        var z = Math.Abs(x) / Math.Sqrt(2);
        var t = 1 / (1 + (0.3275911 * z));
        var poly = t * (0.254829592 + (t * (-0.284496736 + (t * (1.421413741 + (t * (-1.453152027 + (t * 1.061405429))))))));
        var erf = 1 - (poly * Math.Exp(-z * z));
        return x >= 0 ? (1 + erf) / 2 : (1 - erf) / 2;
    }
}
