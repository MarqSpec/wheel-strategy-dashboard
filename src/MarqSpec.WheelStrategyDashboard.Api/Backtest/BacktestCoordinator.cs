using MarqSpec.WheelStrategyDashboard.Core.Backtest;

namespace MarqSpec.WheelStrategyDashboard.Api.Backtest;

// reference: REQUIREMENTS.md FR-14, FR-15;
/// <summary>
/// Runs one backtest at a time in the background of the API process, keeps its progress, and cancels it on request.
/// A second start while one runs is refused rather than queued; a run still going when the API stops is cancelled.
/// </summary>
public sealed partial class BacktestCoordinator(
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    ILogger<BacktestCoordinator> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private Task _current = Task.CompletedTask;
    private CancellationTokenSource? _cancel;
    private long? _runId;
    private BacktestProgress? _progress;

    /// <summary>Whether a backtest is running now.</summary>
    public bool IsRunning => _gate.CurrentCount == 0;

    /// <summary>The run going now, or a completed task; it never faults.</summary>
    public Task Current => _current;

    /// <summary>How far run <paramref name="runId"/> has got; null when it is not the one running.</summary>
    public BacktestProgress? ProgressOf(long runId)
    {
        lock (_lock)
        {
            return _runId == runId ? _progress : null;
        }
    }

    /// <summary>Stores a new run and starts it; null when a backtest is already running.</summary>
    public async Task<BacktestRunView?> TryStartAsync(BacktestRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!await _gate.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return null;
        }

        long? stored = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var backtests = scope.ServiceProvider.GetRequiredService<BacktestService>();
            var run = await backtests.StartAsync(request, cancellationToken);
            stored = run.Id;
            var progress = new BacktestProgress(BacktestStep.Loading, 0, run.Tickers.Count);
            CancellationToken token;
            lock (_lock)
            {
                _runId = run.Id;
                _progress = progress;
                _cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
                token = _cancel.Token;
            }

            // Once stored, the run starts whether or not the caller is still there.
            var view = await backtests.GetAsync(run.Id, progress, CancellationToken.None)
                ?? throw new InvalidOperationException("A stored run could not be read back.");
            _current = Task.Run(() => ExecuteAsync(run.Id, token), CancellationToken.None);
            return view;
        }
        catch
        {
            if (stored is { } runId)
            {
                await FailAsync(runId);
            }

            Clear();
            _gate.Release();
            throw;
        }
    }

    /// <summary>Asks run <paramref name="runId"/> to stop; false when it is not the one running.</summary>
    public bool TryCancel(long runId)
    {
        lock (_lock)
        {
            if (_runId != runId || _cancel is null)
            {
                return false;
            }

            _cancel.Cancel();
            return true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Clear();
        _gate.Dispose();
    }

    private async Task ExecuteAsync(long runId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BacktestService>()
                .RunAsync(runId, new Reporter(this, runId), cancellationToken);
        }
#pragma warning disable CA1031 // The run is stored as failed whatever went wrong; nothing is left to throw to.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRunFailed(logger, ex.GetType().Name);
            await FailAsync(runId);
        }
        finally
        {
            Clear();
            _gate.Release();
        }
    }

    private void Report(long runId, BacktestProgress progress)
    {
        lock (_lock)
        {
            if (_runId == runId)
            {
                _progress = progress;
            }
        }
    }

    private void Clear()
    {
        lock (_lock)
        {
            _runId = null;
            _progress = null;
            _cancel?.Dispose();
            _cancel = null;
        }
    }

    private async Task FailAsync(long runId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BacktestService>()
                .FailAsync(runId, "The run stopped on an error in the API; the log names its type.", CancellationToken.None);
        }
#pragma warning disable CA1031 // The store itself is failing; the next start closes the run (CancelInterruptedAsync).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStoreFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Backtest: the run stopped on a {Exception}; it is stored as failed.")]
    private static partial void LogRunFailed(ILogger logger, string exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Backtest: the failed run could not be stored ({Exception}); the next start marks it.")]
    private static partial void LogStoreFailed(ILogger logger, string exception);

    // Sets the progress as it is reported, on the run's own thread, so a read never sees an older step.
    private sealed class Reporter(BacktestCoordinator owner, long runId) : IProgress<BacktestProgress>
    {
        public void Report(BacktestProgress value) => owner.Report(runId, value);
    }
}

/// <summary>Closes the runs a stopped API left running, before the API takes requests.</summary>
public sealed partial class BacktestStartup(IServiceScopeFactory scopes, ILogger<BacktestStartup> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var closed = await scope.ServiceProvider.GetRequiredService<BacktestService>().CancelInterruptedAsync(cancellationToken);
            if (closed > 0)
            {
                LogClosed(logger, closed);
            }
        }
#pragma warning disable CA1031 // A store that is down at start-up must not stop the API; the next start tries again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex.GetType().Name);
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Backtest: {Count} run(s) left running by a stopped API marked cancelled.")]
    private static partial void LogClosed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backtest: the runs left running could not be closed ({Exception}).")]
    private static partial void LogFailed(ILogger logger, string exception);
}
