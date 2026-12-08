using MarqSpec.WheelStrategyDashboard.Core.Backtest;
using MarqSpec.WheelStrategyDashboard.Core.Positions;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Backtest;

// reference: REQUIREMENTS.md FR-13.2, D-21;
/// <summary>
/// Purges cached backtest rows older than <see cref="BacktestDataOptions.RetentionYears"/>, once at start-up and then
/// every <see cref="BacktestCacheJobOptions.PurgeIntervalHours"/>. A pass that fails is logged by its exception type
/// and tried again after a minute. Nothing it does places an order (D-8).
/// </summary>
public sealed partial class BacktestCachePurgeJob(
    IServiceScopeFactory scopes,
    IOptions<BacktestDataOptions> retention,
    IOptions<BacktestCacheJobOptions> schedule,
    TimeProvider clock,
    ILogger<BacktestCachePurgeJob> logger) : BackgroundService
{
    /// <summary>
    /// The first session kept: today's New York date, read from <paramref name="clock"/>, minus
    /// <see cref="BacktestDataOptions.RetentionYears"/>. A row dated before it is purged.
    /// </summary>
    public static DateOnly Cutoff(BacktestDataOptions retention, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(clock);
        return retention.RetentionCutoff(MarketDate.Of(clock.GetUtcNow()));
    }

    /// <summary>One pass: the clock and the configured years decide the cutoff, then the purge applies it.</summary>
    public async Task<(DateOnly Cutoff, int Tickers)> PurgeOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var cutoff = Cutoff(retention.Value, clock);
        var tickers = await scope.ServiceProvider.GetRequiredService<IBacktestCachePurge>()
            .PurgeOlderThanAsync(cutoff, cancellationToken).ConfigureAwait(false);
        return (cutoff, tickers);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!schedule.Value.PurgeEnabled)
        {
            return;
        }

        var interval = TimeSpan.FromHours(schedule.Value.PurgeIntervalHours);
        while (!stoppingToken.IsCancellationRequested)
        {
            var failed = await PassAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                await Task.Delay(failed ? TimeSpan.FromMinutes(1) : interval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<bool> PassAsync(CancellationToken stoppingToken)
    {
        try
        {
            var (cutoff, tickers) = await PurgeOnceAsync(stoppingToken).ConfigureAwait(false);
            if (tickers > 0)
            {
                LogPurged(logger, cutoff, tickers);
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
#pragma warning disable CA1031 // Logged by type only, so no connection string reaches the log (NFR-2).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPassFailed(logger, ex.GetType().Name);
            return true;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Backtest cache: purged rows before {Cutoff} for {Tickers} tickers.")]
    private static partial void LogPurged(ILogger logger, DateOnly cutoff, int tickers);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backtest cache: a purge failed with {Exception}; the next pass tries again.")]
    private static partial void LogPassFailed(ILogger logger, string exception);
}
