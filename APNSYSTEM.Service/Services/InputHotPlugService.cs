using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace APNSYSTEM.Service.Services;

/// <summary>
/// Periodic hot-plug monitor for Raw Input keyboards and mice.
/// Fault-isolates only affected seats when a USB device is unplugged or replugged.
/// </summary>
public sealed class InputHotPlugService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    private readonly InputRoutingEngine _inputEngine;
    private readonly AuditLogger _auditLogger;
    private readonly ILogger<InputHotPlugService> _logger;

    public InputHotPlugService(
        InputRoutingEngine inputEngine,
        AuditLogger auditLogger,
        ILogger<InputHotPlugService> logger)
    {
        _inputEngine = inputEngine;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("APNSYSTEM Input Hot-Plug Monitor started (interval: {Seconds}s).", PollInterval.TotalSeconds);
        _auditLogger.Write("INFO", "INPUT_MONITOR_START", "SYSTEM", $"interval={PollInterval.TotalSeconds}s");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _inputEngine.PollDeviceChanges();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Input hot-plug poll error.");
                _auditLogger.Write("ERROR", "INPUT_MONITOR_ERROR", "SYSTEM", ex.Message);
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

        _auditLogger.Write("INFO", "INPUT_MONITOR_STOP", "SYSTEM", "Input monitor stopped.");
    }
}
