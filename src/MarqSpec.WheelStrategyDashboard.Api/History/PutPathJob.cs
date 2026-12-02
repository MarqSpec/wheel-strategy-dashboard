using MarqSpec.WheelStrategyDashboard.Core.History;
using Microsoft.Extensions.Options;

namespace MarqSpec.WheelStrategyDashboard.Api.History;

// reference: REQUIREMENTS.md FR-12;
/// <summary>
/// Reads the paths of the scanned puts that have expired, one batch per pass, so the History measures follow every
/// put without reading the market on a request. A pass that fails is logged, and the next one tries again.
/// </summary>
public sealed partial class PutPathJob(
    IServiceScopeFactory scopes,
    IOptions<HistoryOptions> options,
    TimeProvider clock,
    ILogger<PutPathJob> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.ReadEnabled)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(settings.ReadIntervalMinutes);
        while (!stoppingToken.IsCancellationRequested)
        {
            await PassAsync(settings.ReadBatch, stoppingToken);
            try
            {
                await Task.Delay(interval, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PassAsync(int batch, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var (read, waiting) = await scope.ServiceProvider.GetRequiredService<PutPathReader>().ReadDueAsync(batch, stoppingToken);
            if (read > 0 || waiting > 0)
            {
                LogPass(logger, read, waiting);
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Logged by type only, so no connection string or key reaches the log (NFR-2).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPassFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Put paths: {Read} read, {Waiting} still waiting.")]
    private static partial void LogPass(ILogger logger, int read, int waiting);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Put paths: a pass failed with {Exception}; the next pass tries again.")]
    private static partial void LogPassFailed(ILogger logger, string exception);
}
