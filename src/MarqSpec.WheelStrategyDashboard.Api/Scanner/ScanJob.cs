using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using MarqSpec.WheelStrategyDashboard.Providers;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

// reference: REQUIREMENTS.md FR-4 (D-5, D-29);
/// <summary>
/// The scheduled scan: on each slot of <see cref="ScanSchedule"/> in the sessions of the provider's calendar
/// (<see cref="ScanCalendar"/>) it scans with the filter the user pinned as the schedule's
/// (<see cref="ScanScheduleStore"/>); a scan on demand never changes that filter. With no filter pinned, while the
/// user has paused it, or while the calendar cannot be read, no scheduled scan starts. At start-up it marks any run a
/// stopped process left running.
/// </summary>
public sealed partial class ScanJob(
    ScanCoordinator coordinator,
    ScanCalendar calendar,
    IServiceScopeFactory scopes,
    IOptions<ScannerOptions> options,
    TimeProvider clock,
    ILogger<ScanJob> logger) : BackgroundService
{
    /// <summary>
    /// When the next scheduled scan runs: null when the schedule is off, paused or has no filter pinned, or the calendar
    /// (<paramref name="sessions"/>) could not be read or holds no session that late.
    /// </summary>
    public static DateTimeOffset? NextRun(ScannerOptions options, ScanScheduleSettings settings,
        IReadOnlyList<MarketSession>? sessions, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        return options.ScheduleEnabled && !settings.Paused && settings.Filter is not null && sessions is not null
            ? ScanSchedule.Next(now, TimeSpan.FromMinutes(options.IntervalMinutes), sessions)
            : null;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Guarded(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var marked = await scope.ServiceProvider.GetRequiredService<ScanService>().FailInterruptedAsync(stoppingToken);
            if (marked > 0)
            {
                LogMarkedInterrupted(logger, marked);
            }
        });

        if (!options.Value.ScheduleEnabled)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(options.Value.IntervalMinutes);
        while (!stoppingToken.IsCancellationRequested)
        {
            // A second past now, so a scan that ends inside its own slot never starts that slot again.
            var sessions = await calendar.SessionsAsync(stoppingToken);
            var next = sessions is null ? null : ScanSchedule.Next(clock.GetUtcNow().AddSeconds(1), interval, sessions);
            if (next is null)
            {
                // No calendar, or no session in it: look again an interval later.
                LogNoSlot(logger);
            }

            try
            {
                var wait = (next ?? clock.GetUtcNow() + interval) - clock.GetUtcNow();
                await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (next is not null)
            {
                await Guarded(() => RunScheduledAsync(stoppingToken));
            }
        }
    }

    private async Task RunScheduledAsync(CancellationToken stoppingToken)
    {
        ScanScheduleSettings settings;
        await using (var scope = scopes.CreateAsyncScope())
        {
            settings = await scope.ServiceProvider.GetRequiredService<ScanScheduleStore>().ReadAsync(stoppingToken);
        }

        if (settings.Paused)
        {
            LogPaused(logger);
            return;
        }

        if (settings.Filter is not { } filter)
        {
            LogNoFilter(logger);
            return;
        }

        if (await coordinator.TryStartAsync(filter, ScanTrigger.Scheduled, stoppingToken) is null)
        {
            LogSkippedBusy(logger);
            return;
        }

        await coordinator.Current;
    }

    // The job never stops the host: a store or provider that is down is logged, and the next slot tries again.
    private async Task Guarded(Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // See above: logged by type only, so no connection string or key reaches the log (NFR-2).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStepFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan job: {Count} run(s) left running by a stopped process were marked.")]
    private static partial void LogMarkedInterrupted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan job: no filter is pinned for the schedule; this slot is skipped.")]
    private static partial void LogNoFilter(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan job: the schedule is paused; this slot is skipped.")]
    private static partial void LogPaused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan job: no slot is known from the market calendar; it looks again an interval later.")]
    private static partial void LogNoSlot(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan job: a scan was already running; this slot is skipped.")]
    private static partial void LogSkippedBusy(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan job: a step failed with {Exception}; the next slot tries again.")]
    private static partial void LogStepFailed(ILogger logger, string exception);
}
