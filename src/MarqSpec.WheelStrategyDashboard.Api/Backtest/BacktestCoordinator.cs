using MarqSpec.WheelStrategyDashboard.Core.Backtest;

namespace MarqSpec.WheelStrategyDashboard.Api.Backtest;

/// <summary>What a cancel came to.</summary>
public enum CancelOutcome
{
    /// <summary>The run was asked to stop; it is stored as cancelled.</summary>
    Accepted,

    /// <summary>The run named is not the one running.</summary>
    NotRunning,

    /// <summary>The run has started to store how it ended, complete or failed; it is not stopped and ends as stored.</summary>
    Saving,
}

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
    private bool _saving;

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
        var token = CancellationToken.None;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var backtests = scope.ServiceProvider.GetRequiredService<BacktestService>();
            var run = await backtests.StartAsync(request, cancellationToken);
            stored = run.Id;
            var progress = new BacktestProgress(BacktestStep.Loading, 0, run.Tickers.Count);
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
                await EndOnErrorAsync(runId, token);
            }

            Clear();
            _gate.Release();
            throw;
        }
    }

    /// <summary>
    /// Asks run <paramref name="runId"/> to stop. <see cref="CancelOutcome.Saving"/> once it has started to store how it
    /// ended, its result or a failure, when it is no longer stopped; <see cref="CancelOutcome.NotRunning"/>
    /// when it is not the one running.
    /// </summary>
    public CancelOutcome TryCancel(long runId)
    {
        // Decided under the same lock as the saving mark (TryMarkFinishing), so a cancel lands wholly before the run
        // starts to store its end, and stops it, or after, and is refused: a 202 always ends cancelled.
        lock (_lock)
        {
            if (_runId != runId || _cancel is null)
            {
                return CancelOutcome.NotRunning;
            }

            if (_saving)
            {
                return CancelOutcome.Saving;
            }

            _cancel.Cancel();
            return CancelOutcome.Accepted;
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
                .RunAsync(runId, new Reporter(this, runId), cancellationToken, () =>
                {
                    if (!TryMarkFinishing(runId, cancellationToken))
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                });
        }
#pragma warning disable CA1031 // The run is stored as failed whatever went wrong; nothing is left to throw to.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRunFailed(logger, ex.GetType().Name);
            await EndOnErrorAsync(runId, cancellationToken);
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

    // Called just before run runId stores how it ended: its result or a provider failure (BacktestService.RunAsync), or
    // an unexpected error (EndOnErrorAsync). False when a cancel was accepted, or the API began to stop, first, so the
    // run is stored cancelled instead; otherwise TryCancel answers Saving from here on. A run already marked stays
    // marked, even once the API stops, so one that refused a cancel ends as stored, here failed when its save fails.
    private bool TryMarkFinishing(long runId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_saving && _runId == runId)
            {
                return true;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (_runId == runId)
            {
                _saving = true;
            }

            return true;
        }
    }

    // An error the run did not store itself: failed, unless a cancel was accepted before it, which ends cancelled.
    private async Task EndOnErrorAsync(long runId, CancellationToken cancellationToken)
    {
        if (TryMarkFinishing(runId, cancellationToken))
        {
            await FailAsync(runId);
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BacktestService>().CancelAsync(runId, CancellationToken.None);
        }
#pragma warning disable CA1031 // The store itself is failing; the next start closes the run (CancelInterruptedAsync).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStoreFailed(logger, ex.GetType().Name);
        }
    }

    private void Clear()
    {
        lock (_lock)
        {
            _runId = null;
            _progress = null;
            _saving = false;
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Backtest: the run stopped on a {Exception}; it is stored as failed, or cancelled when a cancel was accepted first.")]
    private static partial void LogRunFailed(ILogger logger, string exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Backtest: the stopped run could not be stored ({Exception}); the next start marks it.")]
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
