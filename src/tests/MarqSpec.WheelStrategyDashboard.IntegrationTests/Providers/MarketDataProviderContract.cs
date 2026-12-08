using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Providers;

/// <summary>
/// The one contract every <see cref="IMarketDataProvider"/> meets (FR-16, FR-17, D-2), run unchanged against each
/// provider through the production registration, <c>AddMarketData</c>. Nothing is faked. A derived class whose
/// provider needs settings from the environment declares them with <see cref="RequiresEnvironmentAttribute"/>;
/// without them every test is skipped at discovery, with its reason (<see cref="ProviderContractFactAttribute"/>).
/// </summary>
public abstract class MarketDataProviderContract : IDisposable
{
    private readonly ServiceProvider _services;

    protected MarketDataProviderContract(IEnumerable<KeyValuePair<string, string?>> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        _services = new ServiceCollection()
            .AddLogging()
            .AddMarketData(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    protected abstract Type ExpectedProviderType { get; }

    protected abstract string ExpectedSource { get; }

    protected abstract IReadOnlyCollection<Freshness> AllowedFreshness { get; }

    /// <summary>A ticker the provider lists, with options and daily bars.</summary>
    protected abstract Ticker ProbeTicker { get; }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private IMarketDataProvider Provider => _services.GetRequiredService<IMarketDataProvider>();

    public void Dispose()
    {
        _services.Dispose();
        GC.SuppressFinalize(this);
    }

    private void ShouldBeLabelled(Provenance provenance)
    {
        provenance.Source.Should().Be(ExpectedSource);
        AllowedFreshness.Should().Contain(provenance.Freshness);
        provenance.AsOf.Offset.Should().Be(TimeSpan.Zero);
        provenance.AsOf.Should().BeOnOrBefore(DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [ProviderContractFact]
    public void AddMarketData_ShouldResolveTheProviderUnderTest_WhenItsConfigurationIsGiven()
    {
        Provider.Should().BeOfType(ExpectedProviderType);
    }

    [ProviderContractFact]
    public async Task GetOptionableAssetsAsync_ShouldListLabelledUniqueTickersInOrder_WhenTheUniverseIsRead()
    {
        var assets = await Provider.GetOptionableAssetsAsync(CancellationToken.None);

        assets.Should().NotBeEmpty();
        assets.Select(a => a.Ticker.Value).Should().OnlyHaveUniqueItems().And.BeInAscendingOrder(StringComparer.Ordinal);
        assets.Should().Contain(a => a.Ticker == ProbeTicker);
        assets.Should().AllSatisfy(a => ShouldBeLabelled(a.Provenance));
    }

    [ProviderContractFact]
    public async Task GetLatestStockQuoteAsync_ShouldNeverCrossTheQuote_WhenTheProbeTickerIsQuoted()
    {
        var quote = await Provider.GetLatestStockQuoteAsync(ProbeTicker, CancellationToken.None);

        quote.Ticker.Should().Be(ProbeTicker);
        if (quote is { Bid: { } bid, Ask: { } ask })
        {
            bid.Should().BeLessThanOrEqualTo(ask);
        }

        (quote.Last is null || quote.Last > 0m).Should().BeTrue("a missing price is null, never zero");
        (quote.Last is null == quote.LastTradeAt is null).Should().BeTrue("a trade price comes with its time");
        ShouldBeLabelled(quote.Provenance);
    }

    [ProviderContractFact]
    public async Task GetMarketCalendarAsync_ShouldListWeekdaySessionsInOrder_WhenTheNextFourWeeksAreRead()
    {
        var last = Today.AddDays(27);

        var sessions = await Provider.GetMarketCalendarAsync(Today, last, CancellationToken.None);

        sessions.Should().NotBeEmpty();
        sessions.Select(s => s.Date).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        sessions.Should().OnlyContain(s => s.Date >= Today && s.Date <= last
            && s.Date.DayOfWeek != DayOfWeek.Saturday && s.Date.DayOfWeek != DayOfWeek.Sunday
            && s.Open < s.Close && s.Close <= new TimeOnly(16, 0));
        sessions.Should().AllSatisfy(s => ShouldBeLabelled(s.Provenance));
    }

    [ProviderContractFact]
    public async Task GetDailyBarsAsync_ShouldReturnOrderedSessionsInsideTheRange_WhenTheLastMonthIsRead()
    {
        var first = Today.AddDays(-30);

        var bars = await Provider.GetDailyBarsAsync(ProbeTicker, first, Today, CancellationToken.None);

        bars.Should().NotBeEmpty();
        bars.Select(b => b.Date).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        bars.Should().OnlyContain(b => b.Date >= first && b.Date <= Today && b.Ticker == ProbeTicker
            && b.Low <= b.Open && b.Low <= b.Close && b.High >= b.Open && b.High >= b.Close && b.Low > 0m);
        bars.Should().AllSatisfy(b => ShouldBeLabelled(b.Provenance));
    }

    [ProviderContractFact]
    public async Task GetDailyBarsAsync_ShouldThrowArgumentException_WhenTheRangeIsReversed()
    {
        var provider = Provider;

        var act = () => provider.GetDailyBarsAsync(ProbeTicker, Today, Today.AddDays(-1), CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [ProviderContractFact]
    public async Task GetDailyBarsAsync_ShouldThrowOperationCanceled_WhenTheTokenIsCancelled()
    {
        var provider = Provider;

        var act = () => provider.GetDailyBarsAsync(ProbeTicker, Today.AddDays(-5), Today, new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [ProviderContractFact]
    public async Task GetOptionChainAsync_ShouldReturnACoherentLabelledChain_WhenAListedExpiryIsRead()
    {
        var (expiry, chain) = await FirstListedChainAsync();

        chain.Should().OnlyContain(e => e.Underlying == ProbeTicker && e.Expiry == expiry && e.Symbol.Expiry == expiry
            && e.Symbol.Strike == e.Strike && e.Symbol.Right == e.Right);
        chain.Select(e => e.Symbol).Should().OnlyHaveUniqueItems();
        chain.Select(e => e.Strike).Should().BeInAscendingOrder();
        chain.Where(e => e is { Bid: not null, Ask: not null }).Should().OnlyContain(e => e.Bid <= e.Ask);
        chain.Where(e => e.Right == OptionRight.Put).Should().OnlyContain(e => e.Delta == null || (e.Delta >= -1m && e.Delta <= 0m));
        chain.Where(e => e.Right == OptionRight.Call).Should().OnlyContain(e => e.Delta == null || (e.Delta >= 0m && e.Delta <= 1m));
        chain.Should().OnlyContain(e => (e.Bid == null || e.Bid > 0m) && (e.Ask == null || e.Ask > 0m)
            && (e.Last == null || e.Last > 0m), "a missing price is null, never zero");
        chain.Should().OnlyContain(e => (e.Last == null) == (e.LastTradeAt == null)
            && (e.OpenInterest == null) == (e.OpenInterestDate == null));
        chain.Should().AllSatisfy(e => ShouldBeLabelled(e.Provenance));
    }

    [ProviderContractFact]
    public async Task GetOptionContractsAsync_ShouldListExpiredContractsInOrder_WhenTheLastThreeMonthsAreRead()
    {
        var first = Today.AddDays(-90);
        var last = Today.AddDays(-1);

        var contracts = await Provider.GetOptionContractsAsync(ProbeTicker, first, last, CancellationToken.None);

        contracts.Should().NotBeEmpty("the backtest reads which contracts existed (FR-13.1)");
        contracts.Should().OnlyContain(c => c.Underlying == ProbeTicker && c.Expiry >= first && c.Expiry <= last
            && c.Symbol.Expiry == c.Expiry && c.Symbol.Strike == c.Strike && c.Symbol.Right == c.Right && c.Strike > 0m);
        contracts.Select(c => c.Symbol).Should().OnlyHaveUniqueItems();
        contracts.Should().BeInAscendingOrder(c => c.Expiry);
        contracts.Should().AllSatisfy(c => ShouldBeLabelled(c.Provenance));
    }

    [ProviderContractFact]
    public async Task GetOptionBarsAsync_ShouldReturnTheContractsTradedSessionsInOrder_WhenItsRecentHistoryIsRead()
    {
        var (_, chain) = await FirstListedChainAsync();
        var contract = chain.Where(e => e.Right == OptionRight.Put && e.Volume > 0)
            .DefaultIfEmpty(chain[chain.Count / 2]).First().Symbol;
        var first = Today.AddDays(-20);

        var bars = await Provider.GetOptionBarsAsync(contract, first, Today, CancellationToken.None);

        bars.Select(b => b.Date).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        bars.Should().NotContain(b => !(b.Symbol == contract && b.Date >= first && b.Date <= Today && b.Volume > 0
            && b.Low <= b.Close && b.High >= b.Close));
        foreach (var bar in bars)
        {
            ShouldBeLabelled(bar.Provenance);
        }
    }

    [ProviderContractFact]
    public async Task GetCorporateActionsAsync_ShouldReturnLabelledActionsInsideTheRange_WhenAYearIsRead()
    {
        var first = Today.AddDays(-400);

        var actions = await Provider.GetCorporateActionsAsync(ProbeTicker, first, Today, CancellationToken.None);

        actions.Dividends.Select(d => d.ExDate).Should().BeInAscendingOrder();
        actions.Dividends.Should().NotContain(d => !(d.Ticker == ProbeTicker && d.CashPerShare > 0m
            && d.ExDate >= first && d.ExDate <= Today));
        actions.Splits.Should().NotContain(s => !(s.Ticker == ProbeTicker && s.OldRate > 0m && s.NewRate > 0m
            && s.ExDate >= first && s.ExDate <= Today));
        foreach (var provenance in actions.Dividends.Select(d => d.Provenance).Concat(actions.Splits.Select(s => s.Provenance)))
        {
            ShouldBeLabelled(provenance);
        }
    }

    // The next listed Friday expiry from three weeks out: the provider decides which exist.
    private async Task<(DateOnly Expiry, IReadOnlyList<OptionChainEntry> Chain)> FirstListedChainAsync()
    {
        var friday = Today.AddDays(21);
        while (friday.DayOfWeek != DayOfWeek.Friday)
        {
            friday = friday.AddDays(1);
        }

        for (var week = 0; week < 10; week++, friday = friday.AddDays(7))
        {
            var chain = await Provider.GetOptionChainAsync(ProbeTicker, friday, CancellationToken.None);
            if (chain.Count > 0)
            {
                return (friday, chain);
            }
        }

        throw new InvalidOperationException($"No listed chain for {ProbeTicker} in the ten Fridays from three weeks out.");
    }
}
