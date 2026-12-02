using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

// reference: REQUIREMENTS.md FR-5 (D-6), FR-10;
/// <summary>
/// Applies scan retention on its own schedule: one pass at start-up, then every
/// <see cref="ScanRetentionJobOptions.PurgeIntervalHours"/>. It is not part of <see cref="ScanJob"/>. That job
/// stops when its schedule is off or no scan has run, and its slots are market hours only, so a purge folded
/// into it would not run. A pass that fails is logged by its exception type and tried again after
/// <see cref="RetryDelay"/>, which starts at one minute and doubles up to 15, instead of waiting out the
/// interval. A pass that succeeds goes back to the interval. Nothing it does places an order (D-8).
/// </summary>
public sealed partial class ScanRetentionJob(
    IServiceScopeFactory scopes,
    IOptions<ScanRetentionOptions> retention,
    IOptions<ScanRetentionJobOptions> schedule,
    TimeProvider clock,
    ILogger<ScanRetentionJob> logger) : BackgroundService
{
    /// <summary>
    /// How long to wait after <paramref name="consecutiveFailures"/> failed passes in a row: 1 minute, then 2, 4
    /// and 8, then 15. It does not grow further, and it is not the daily interval.
    /// </summary>
    public static TimeSpan RetryDelay(int consecutiveFailures)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(consecutiveFailures);
        var shift = Math.Min(consecutiveFailures - 1, 4);
        return TimeSpan.FromMinutes(Math.Min(1 << shift, 15));
    }

    /// <summary>The cutoff <see cref="ScanRetentionOptions.CutoffFor"/> computes from the clock's current UTC time.</summary>
    public static DateTimeOffset Cutoff(ScanRetentionOptions retention, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(clock);
        return retention.CutoffFor(clock.GetUtcNow());
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
            // A start the options reject disposes the provider while this job is still starting.
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        if (!schedule.Value.PurgeEnabled)
        {
            return;
        }

        var interval = TimeSpan.FromHours(schedule.Value.PurgeIntervalHours);
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var failed = await PassAsync(stoppingToken).ConfigureAwait(false);
            consecutiveFailures = failed ? consecutiveFailures + 1 : 0;
            var wait = failed ? RetryDelay(consecutiveFailures) : interval;
            try
            {
                await Task.Delay(wait, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One pass: the configured days and the clock's UTC now decide the cutoff, then the purge drains it.</summary>
    public Task<(int Candidates, int Runs)> PurgeOnceAsync(CancellationToken cancellationToken)
        => PurgeOnceAsync(schedule.Value.PurgeBatch, cancellationToken);

    // True when the pass failed and the next wait should be the short retry, not the interval.
    private async Task<bool> PassAsync(CancellationToken stoppingToken)
    {
        try
        {
            var (candidates, runs) = await PurgeOnceAsync(stoppingToken).ConfigureAwait(false);
            LogPurged(logger, candidates, runs);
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
            LogFailed(logger, ex.GetType().Name);
            return true;
        }
    }

    private async Task<(int Candidates, int Runs)> PurgeOnceAsync(int batchSize, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var purge = scope.ServiceProvider.GetRequiredService<IScanRetentionPurge>();
        return await purge.PurgeAsync(Cutoff(retention.Value, clock), batchSize, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan retention: deleted {Candidates} candidate(s) and {Runs} run(s).")]
    private static partial void LogPurged(ILogger logger, int candidates, int runs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan retention: a pass failed with {Exception}; the next pass tries again soon.")]
    private static partial void LogFailed(ILogger logger, string exception);
}
