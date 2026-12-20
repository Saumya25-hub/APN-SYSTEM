using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace APNSYSTEM.Service.Services;

/// <summary>
/// Periodic background watchdog monitoring Windows sessions and registered per-seat agents.
/// </summary>
public sealed class SessionWatchdogService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    private readonly SessionProcessOrchestrator _orchestrator;
    private readonly AuditLogger _auditLogger;
    private readonly ILogger<SessionWatchdogService> _logger;

    public SessionWatchdogService(
        SessionProcessOrchestrator orchestrator,
        AuditLogger auditLogger,
        ILogger<SessionWatchdogService> logger)
    {
        _orchestrator = orchestrator;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("APNSYSTEM Session Watchdog started (interval: {Seconds}s).", PollInterval.TotalSeconds);
        _auditLogger.Write("INFO", "WATCHDOG_START", "SYSTEM", $"interval={PollInterval.TotalSeconds}s");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _orchestrator.WatchdogTick();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Session watchdog tick error.");
                _auditLogger.Write("ERROR", "WATCHDOG_ERROR", "SYSTEM", ex.Message);
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _orchestrator.StopAll();
        _auditLogger.Write("INFO", "WATCHDOG_STOP", "SYSTEM", "All tracked agents stopped cleanly.");
    }
}
