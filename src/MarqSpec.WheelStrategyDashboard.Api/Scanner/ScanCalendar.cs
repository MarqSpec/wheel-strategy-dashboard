using MarqSpec.WheelStrategyDashboard.Core.Positions;
using MarqSpec.WheelStrategyDashboard.Providers;

namespace MarqSpec.WheelStrategyDashboard.Api.Scanner;

// reference: REQUIREMENTS.md FR-4 (D-29);
/// <summary>
/// The market's sessions the scheduled scan runs in, read from the provider's calendar (D-29): from today's New York
/// date for <see cref="DaysAhead"/> days, read once a New York day and shared by the job and the schedule route. A
/// calendar the provider cannot serve is not kept, so the next ask reads it again.
/// </summary>
public sealed partial class ScanCalendar(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScanCalendar> logger)
    : IDisposable
{
    /// <summary>How many days past today the calendar is read: longer than any run of closed days.</summary>
    public const int DaysAhead = 14;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Read? _read;

    /// <summary>The sessions from today's New York date on; null when the provider's calendar cannot be read.</summary>
    public async Task<IReadOnlyList<MarketSession>?> SessionsAsync(CancellationToken cancellationToken)
    {
        var today = MarketDate.Of(clock.GetUtcNow());
        if (_read is { } kept && kept.On == today)
        {
            return kept.Sessions;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_read is { } again && again.On == today)
            {
                return again.Sessions;
            }

            await using var scope = scopes.CreateAsyncScope();
            var market = scope.ServiceProvider.GetRequiredService<IMarketDataProvider>();
            var sessions = await market.GetMarketCalendarAsync(today, today.AddDays(DaysAhead), cancellationToken);
            _read = new Read(today, sessions);
            return sessions;
        }
        catch (MarketDataException ex)
        {
            LogUnreadable(logger, ex.Kind);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private sealed record Read(DateOnly On, IReadOnlyList<MarketSession> Sessions);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scan calendar: the provider's calendar could not be read ({ErrorKind}); no scheduled scan starts until it can.")]
    private static partial void LogUnreadable(ILogger logger, MarketDataErrorKind errorKind);
}
