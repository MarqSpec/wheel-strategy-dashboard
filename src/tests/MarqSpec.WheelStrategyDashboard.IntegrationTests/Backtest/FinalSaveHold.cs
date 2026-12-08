using System.Data.Common;
using MarqSpec.WheelStrategyDashboard.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests.Backtest;

// Holds the save that stores how a backtest run ended, so a test can land a cancel there, on the coordinator or
// through the cancel route.

/// <summary>Where <see cref="FinalSaveHold"/> holds the run's final save.</summary>
internal enum HoldAt
{
    /// <summary>At the start of SaveChanges, before it opens a transaction or sends any SQL.</summary>
    BeforeSave,

    /// <summary>At the save's first command, inside the save.</summary>
    InsideSave,
}

/// <summary>
/// Holds the one save that stores a run as <paramref name="status"/>, once, until <see cref="Release"/> is set; then
/// lets it go on, or throws <see cref="FailWith"/> when one is set, as an error the save itself hits.
/// </summary>
internal sealed class FinalSaveHold(HoldAt at, RunStatus status)
{
    private int _held;

    public HoldAt At { get; } = at;

    /// <summary>Thrown from the held save once it is released, when set.</summary>
    public Exception? FailWith { get; init; }

    public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Both interceptors, to add to the context's options.</summary>
    public IInterceptor[] Interceptors() => [new HoldBeforeSave(this), new HoldInsideSave(this)];

    public async Task HoldAsync(HoldAt where, DbContext? context)
    {
        if (where != At || context is null
            || !context.ChangeTracker.Entries<BacktestRun>().Any(e => e.Entity.Status == status)
            || Interlocked.Exchange(ref _held, 1) == 1)
        {
            return;
        }

        Reached.TrySetResult();
        await Release.Task.WaitAsync(TimeSpan.FromMinutes(2));
        if (FailWith is { } failure)
        {
            throw failure;
        }
    }

    private sealed class HoldBeforeSave(FinalSaveHold hold) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await hold.HoldAsync(HoldAt.BeforeSave, eventData.Context);
            return result;
        }
    }

    private sealed class HoldInsideSave(FinalSaveHold hold) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await hold.HoldAsync(HoldAt.InsideSave, eventData.Context);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await hold.HoldAsync(HoldAt.InsideSave, eventData.Context);
            return result;
        }
    }
}
