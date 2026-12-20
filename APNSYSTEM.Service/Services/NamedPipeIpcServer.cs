using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using APNSYSTEM.Engine.Ipc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace APNSYSTEM.Service.Services;

public sealed class NamedPipeIpcServer : BackgroundService
{
    private const int MaxServerInstances = 4;

    private readonly EngineCommandDispatcher _dispatcher;
    private readonly AuditLogger _auditLogger;
    private readonly ILogger<NamedPipeIpcServer> _logger;
    private readonly bool _allowCurrentUserDevMode;
    private readonly string _pipeName;

    public NamedPipeIpcServer(
        EngineCommandDispatcher dispatcher,
        AuditLogger auditLogger,
        ILogger<NamedPipeIpcServer> logger,
        bool allowCurrentUserDevMode,
        string pipeName = IpcProtocol.PipeName)
    {
        _dispatcher = dispatcher;
        _auditLogger = auditLogger;
        _logger = logger;
        _allowCurrentUserDevMode = allowCurrentUserDevMode;
        _pipeName = pipeName;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string mode = _allowCurrentUserDevMode ? "DEV_CURRENT_USER_ONLY" : "SERVICE_SY_BA_ONLY";
        _logger.LogInformation("APNSYSTEM Named Pipe IPC server starting on \\\\.\\pipe\\{PipeName} ({Mode})", _pipeName, mode);
        _auditLogger.Write("INFO", "IPC_SERVER_START", "SYSTEM", $"pipe={_pipeName} mode={mode}");

        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                PipeSecurity security = BuildPipeSecurity();
                server = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    MaxServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 64 * 1024,
                    outBufferSize: 64 * 1024,
                    security);

                await server.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
                _ = HandleClientAsync(server, stoppingToken);
                server = null; // Ownership transferred to client task
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Named pipe accept error.");
                _auditLogger.Write("ERROR", "IPC_ACCEPT_ERROR", "SYSTEM", ex.Message);
                await Task.Delay(500, stoppingToken).ConfigureAwait(false);
            }
            finally
            {
                server?.Dispose();
            }
        }

        _auditLogger.Write("INFO", "IPC_SERVER_STOP", "SYSTEM", $"pipe={_pipeName}");
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        {
            string caller = "Unknown";
            try
            {
                IpcRequest? request = await IpcProtocol.ReadFrameAsync<IpcRequest>(pipe, ct).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                // Read caller identity safely without running privileged work under caller token
                try
                {
                    pipe.RunAsClient(() =>
                    {
                        using var identity = WindowsIdentity.GetCurrent();
                        caller = identity.Name;
                    });
                }
                catch
                {
                    caller = "Unidentified";
                }

                IpcResponse response = _dispatcher.Dispatch(request, caller);
                await IpcProtocol.WriteFrameAsync(pipe, response, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _auditLogger.Write("WARN", "IPC_CLIENT_ERROR", caller, ex.Message);
                try
                {
                    await IpcProtocol.WriteFrameAsync(
                        pipe,
                        IpcResponse.Failure("unknown", "FRAME_ERROR", ex.Message),
                        ct).ConfigureAwait(false);
                }
                catch
                {
                    // Client likely disconnected
                }
            }
        }
    }

    private PipeSecurity BuildPipeSecurity()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        if (_allowCurrentUserDevMode)
        {
            // Dev --console mode: strictly allow ONLY the current Windows user SID (never Everyone/Anonymous)
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is not null)
            {
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
        }
        else
        {
            // Production Session 0 Windows Service mode: D:P(A;;GA;;;SY)(A;;GA;;;BA)
            var localSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.AddAccessRule(new PipeAccessRule(localSystem, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        return security;
    }
}
