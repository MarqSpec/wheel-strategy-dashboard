using MarqSpec.WheelStrategyDashboard.Core.Data;
using MarqSpec.WheelStrategyDashboard.Core.Scanning;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

// reference: REQUIREMENTS.md FR-4;
/// <summary>
/// Runs one scan at a time, scheduled or on demand, in the background of the API process. A second start while a
/// scan runs is refused rather than queued; a scan still running when the API stops is stored as cancelled.
/// </summary>
public sealed partial class ScanCoordinator(
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    ILogger<ScanCoordinator> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Task _current = Task.CompletedTask;

    /// <summary>Whether a scan is running now.</summary>
    public bool IsRunning => _gate.CurrentCount == 0;

    /// <summary>The scan running now, or a completed task; it never faults.</summary>
    public Task Current => _current;

    /// <summary>Stores a new run and starts it; null when a scan is already running.</summary>
    public async Task<ScanRunView?> TryStartAsync(ScanFilter filter, ScanTrigger trigger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (!await _gate.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return null;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var scans = scope.ServiceProvider.GetRequiredService<ScanService>();
            var run = await scans.StartAsync(filter, trigger, cancellationToken);
            var view = await scans.GetAsync(run.Id, cancellationToken)
                ?? throw new InvalidOperationException("A stored run could not be read back.");
            _current = Task.Run(() => ExecuteAsync(run.Id), CancellationToken.None);
            return view;
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private async Task ExecuteAsync(long runId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ScanService>().RunAsync(runId, lifetime.ApplicationStopping);
        }
#pragma warning disable CA1031 // The run is stored as failed whatever went wrong; nothing is left to throw to.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogScanFailed(logger, ex.GetType().Name);
            await FailAsync(runId);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task FailAsync(long runId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ScanService>()
                .FailAsync(runId, "The scan stopped on an error in the API; the log names its type.", CancellationToken.None);
        }
#pragma warning disable CA1031 // The store itself is failing; the next start closes the run (FailInterruptedAsync).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStoreFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Scan: the run stopped on a {Exception}; it is stored as failed.")]
    private static partial void LogScanFailed(ILogger logger, string exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Scan: the failed run could not be stored ({Exception}); the next start marks it.")]
    private static partial void LogStoreFailed(ILogger logger, string exception);
}
