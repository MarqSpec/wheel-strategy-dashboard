using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

// reference: REQUIREMENTS.md FR-4 (D-5);
/// <summary>
/// The scheduled scan: on each slot of <see cref="ScanSchedule"/> in market hours it scans again with the filter of
/// the newest run, so the list stays current with what the user last asked for. Before the first run there is no
/// filter, and nothing is scheduled. At start-up it marks any run a stopped process left running.
/// </summary>
public sealed partial class ScanJob(
    ScanCoordinator coordinator,
    IServiceScopeFactory scopes,
    IOptions<ScannerOptions> options,
    TimeProvider clock,
    ILogger<ScanJob> logger) : BackgroundService
{
    /// <summary>When the next scheduled scan runs: null when the schedule is off or no scan has run yet.</summary>
    public static DateTimeOffset? NextRun(ScannerOptions options, bool hasFilter, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ScheduleEnabled && hasFilter ? ScanSchedule.Next(now, TimeSpan.FromMinutes(options.IntervalMinutes)) : null;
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
            var next = ScanSchedule.Next(clock.GetUtcNow().AddSeconds(1), interval);
            try
            {
                await Task.Delay(next - clock.GetUtcNow() is { } wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero,
                    clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await Guarded(() => RunScheduledAsync(stoppingToken));
        }
    }

    private async Task RunScheduledAsync(CancellationToken stoppingToken)
    {
        ScanFilter? filter;
        await using (var scope = scopes.CreateAsyncScope())
        {
            filter = await scope.ServiceProvider.GetRequiredService<ScanService>().LastFilterAsync(stoppingToken);
        }

        if (filter is null)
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan job: no scan has run yet, so there is no filter to repeat.")]
    private static partial void LogNoFilter(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scan job: a scan was already running; this slot is skipped.")]
    private static partial void LogSkippedBusy(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan job: a step failed with {Exception}; the next slot tries again.")]
    private static partial void LogStepFailed(ILogger logger, string exception);
}
