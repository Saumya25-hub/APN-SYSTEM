using System.Diagnostics;
using System.Text.Json;
using APNSYSTEM.Engine;
using APNSYSTEM.Engine.Ipc;
using APNSYSTEM.Engine.Models;
using APNSYSTEM.Engine.Services;

namespace APNSYSTEM.Service.Services;

public sealed class EngineCommandDispatcher
{
    private readonly EngineHost _engineHost;
    private readonly AuditLogger _auditLogger;
    private readonly SessionProcessOrchestrator _orchestrator;
    private readonly DisplayTopologyEngine _displayEngine;
    private readonly InputRoutingEngine _inputEngine;
    private readonly StudentIsolationEngine _isolationEngine;
    private readonly bool _runningAsService;
    private readonly string _pipeSecurityMode;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;

    private EngineDiagnosticBundle? _lastBundle;

    public EngineCommandDispatcher(
        EngineHost engineHost,
        AuditLogger auditLogger,
        SessionProcessOrchestrator orchestrator,
        DisplayTopologyEngine displayEngine,
        InputRoutingEngine inputEngine,
        StudentIsolationEngine isolationEngine,
        bool runningAsService,
        string pipeSecurityMode)
    {
        _engineHost = engineHost;
        _auditLogger = auditLogger;
        _orchestrator = orchestrator;
        _displayEngine = displayEngine;
        _inputEngine = inputEngine;
        _isolationEngine = isolationEngine;
        _runningAsService = runningAsService;
        _pipeSecurityMode = pipeSecurityMode;
    }

    public IpcResponse Dispatch(IpcRequest request, string callerIdentity)
    {
        if (request.ProtocolVersion != IpcProtocol.ProtocolVersion)
        {
            _auditLogger.Write("WARN", "IPC_PROTOCOL_MISMATCH", callerIdentity, $"client={request.ProtocolVersion} server={IpcProtocol.ProtocolVersion}");
            return IpcResponse.Failure(request.RequestId, "PROTOCOL_MISMATCH", $"Unsupported protocol version {request.ProtocolVersion}.");
        }

        try
        {
            return request.Command switch
            {
                IpcCommands.Ping => HandlePing(request.RequestId, callerIdentity),
                IpcCommands.GetStatus => HandleGetStatus(request.RequestId, callerIdentity),
                IpcCommands.RunScan => HandleRunScan(request.RequestId, callerIdentity),
                IpcCommands.GetConsentManifest => HandleGetManifest(request.RequestId, callerIdentity),
                IpcCommands.GrantConsent => HandleGrantConsent(request, callerIdentity),
                IpcCommands.RevokeConsent => HandleRevokeConsent(request.RequestId, callerIdentity),
                IpcCommands.GetAuditTail => HandleGetAuditTail(request, callerIdentity),
                IpcCommands.ApplyEngineConfig => HandleApplyEngineConfig(request.RequestId, callerIdentity),
                IpcCommands.ListSessions => HandleListSessions(request.RequestId, callerIdentity),
                IpcCommands.RegisterSeatAgent => HandleRegisterSeatAgent(request, callerIdentity),
                IpcCommands.ListSeatAgents => HandleListSeatAgents(request.RequestId, callerIdentity),
                IpcCommands.StopSeatAgent => HandleStopSeatAgent(request, callerIdentity),
                IpcCommands.GetDisplayTopology => HandleGetDisplayTopology(request.RequestId, callerIdentity),
                IpcCommands.ValidateDisplayTopology => HandleValidateDisplayTopology(request, callerIdentity),
                IpcCommands.ApplyDisplayTopology => HandleApplyDisplayTopology(request, callerIdentity),
                IpcCommands.ConfirmDisplayChange => HandleConfirmDisplayChange(request.RequestId, callerIdentity),
                IpcCommands.RevertDisplayChange => HandleRevertDisplayChange(request.RequestId, callerIdentity),
                IpcCommands.GetInputTopology => HandleGetInputTopology(request.RequestId, callerIdentity),
                IpcCommands.BindSeatInput => HandleBindSeatInput(request, callerIdentity),
                IpcCommands.UnbindSeatInput => HandleUnbindSeatInput(request, callerIdentity),
                IpcCommands.GetHyperVUsbSpec => HandleGetHyperVUsbSpec(request.RequestId, callerIdentity),
                IpcCommands.GetSafetyState => HandleGetSafetyState(request.RequestId, callerIdentity),
                IpcCommands.ProvisionStudentFolder => HandleProvisionStudentFolder(request, callerIdentity),
                IpcCommands.ResetStudentFolder => HandleResetStudentFolder(request, callerIdentity),
                IpcCommands.ClearSafeBypass => HandleClearSafeBypass(request.RequestId, callerIdentity),
                IpcCommands.EmergencyRestore => HandleEmergencyRestore(request.RequestId, callerIdentity),
                _ => HandleUnknown(request, callerIdentity)
            };
        }
        catch (Exception ex)
        {
            _auditLogger.Write("ERROR", "IPC_HANDLER_ERROR", callerIdentity, $"cmd={request.Command} err={ex.Message}");
            return IpcResponse.Failure(request.RequestId, "INTERNAL_ERROR", ex.Message);
        }
    }

    private IpcResponse HandlePing(string requestId, string caller)
    {
        using Process proc = Process.GetCurrentProcess();
        var data = new PingResponse(
            EngineVersion: EngineHost.EngineVersion,
            ProtocolVersion: IpcProtocol.ProtocolVersion,
            ProcessId: proc.Id,
            SessionId: proc.SessionId,
            RunningAsService: _runningAsService,
            PipeSecurityMode: _pipeSecurityMode,
            UptimeSeconds: Math.Round((DateTimeOffset.Now - _startedAt).TotalSeconds, 2));

        _auditLogger.Write("INFO", "IPC_PING", caller, $"session={proc.SessionId} service={_runningAsService}");
        return IpcResponse.Success(requestId, data);
    }

    private IpcResponse HandleGetStatus(string requestId, string caller)
    {
        bool consentValid = _engineHost.ConsentService.IsConsentValid();
        var data = new EngineServiceStatusResponse(
            IsElevated: OsCapabilityScanner.IsProcessElevated(),
            ConsentValid: consentValid,
            ManifestVersion: PermissionConsentService.CurrentManifestVersion,
            RecommendedBackend: _lastBundle?.Verdict.RecommendedBackend.ToString() ?? "NotScannedYet",
            EstimatedSafeSeats: _lastBundle?.Verdict.EstimatedSafeSeats ?? 0,
            LastScanAt: _lastBundle?.GeneratedAt,
            AuditLogPath: _auditLogger.LogPath);

        _auditLogger.Write("INFO", "IPC_GET_STATUS", caller, $"consent={consentValid} backend={data.RecommendedBackend}");
        return IpcResponse.Success(requestId, data);
    }

    private IpcResponse HandleRunScan(string requestId, string caller)
    {
        _lastBundle = _engineHost.RunDiagnosticScan();
        _engineHost.WriteDiagnosticBundle(_lastBundle);
        _auditLogger.Write("INFO", "IPC_RUN_SCAN", caller, $"backend={_lastBundle.Verdict.RecommendedBackend} seats={_lastBundle.Verdict.EstimatedSafeSeats}");
        return IpcResponse.Success(requestId, _lastBundle);
    }

    private IpcResponse HandleGetManifest(string requestId, string caller)
    {
        var data = new ConsentManifestResponse(
            ManifestVersion: PermissionConsentService.CurrentManifestVersion,
            ManifestSha256: _engineHost.ConsentService.ComputeManifestHash(),
            Permissions: _engineHost.ConsentService.Manifest);

        _auditLogger.Write("INFO", "IPC_GET_MANIFEST", caller, $"version={data.ManifestVersion}");
        return IpcResponse.Success(requestId, data);
    }

    private IpcResponse HandleGrantConsent(IpcRequest request, string caller)
    {
        if (request.Payload is null)
        {
            return IpcResponse.Failure(request.RequestId, "MISSING_PAYLOAD", "GrantConsent requires manifestVersion and manifestSha256.");
        }

        GrantConsentRequest? req = request.Payload.Value.Deserialize<GrantConsentRequest>(IpcProtocol.JsonOptions);
        if (req is null)
        {
            return IpcResponse.Failure(request.RequestId, "INVALID_PAYLOAD", "Could not parse GrantConsentRequest.");
        }

        string expectedHash = _engineHost.ConsentService.ComputeManifestHash();
        if (!string.Equals(req.ManifestVersion, PermissionConsentService.CurrentManifestVersion, StringComparison.Ordinal) ||
            !string.Equals(req.ManifestSha256, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            _auditLogger.Write("SECURITY", "CONSENT_REJECTED", caller, "Manifest version or SHA-256 mismatch.");
            return IpcResponse.Failure(request.RequestId, "MANIFEST_MISMATCH", "Manifest version or SHA-256 does not match current server manifest.");
        }

        ConsentRecord record = _engineHost.ConsentService.GrantConsent(req.ApprovedScopes);
        _auditLogger.Write("SECURITY", "CONSENT_GRANTED_IPC", caller, $"version={record.ManifestVersion} scopes={record.ApprovedScopes.Count}");
        return IpcResponse.Success(request.RequestId, record);
    }

    private IpcResponse HandleRevokeConsent(string requestId, string caller)
    {
        _engineHost.ConsentService.RevokeConsent();
        _auditLogger.Write("SECURITY", "CONSENT_REVOKED_IPC", caller, "Explicit revoke received via IPC.");
        return IpcResponse.Success(requestId, new { revoked = true });
    }

    private IpcResponse HandleGetAuditTail(IpcRequest request, string caller)
    {
        int lineCount = 50;
        if (request.Payload is JsonElement elem)
        {
            AuditTailRequest? tailReq = elem.Deserialize<AuditTailRequest>(IpcProtocol.JsonOptions);
            if (tailReq is not null)
            {
                lineCount = tailReq.LineCount;
            }
        }

        var lines = _auditLogger.ReadTail(lineCount);
        return IpcResponse.Success(request.RequestId, new AuditTailResponse(_auditLogger.LogPath, lines));
    }

    private IpcResponse HandleApplyEngineConfig(string requestId, string caller)
    {
        if (!_engineHost.ConsentService.IsConsentValid())
        {
            _auditLogger.Write("SECURITY", "APPLY_BLOCKED_NO_CONSENT", caller, "Blocked privileged action: consent not granted.");
            return IpcResponse.Failure(requestId, "CONSENT_REQUIRED", "Explicit user consent must be granted before applying engine config.");
        }

        _auditLogger.Write("INFO", "APPLY_NOT_IMPLEMENTED", caller, "Engine session/display execution arrives in Phases E2-E4.");
        return IpcResponse.Failure(requestId, "PHASE_NOT_IMPLEMENTED", "Consent verified. Actual session/display/input orchestration is scheduled for Phases E2-E4.");
    }

    private IpcResponse HandleUnknown(IpcRequest request, string caller)
    {
        _auditLogger.Write("WARN", "IPC_UNKNOWN_COMMAND", caller, $"cmd={request.Command}");
        return IpcResponse.Failure(request.RequestId, "UNKNOWN_COMMAND", $"Unknown command: {request.Command}");
    }

    private IpcResponse HandleListSessions(string requestId, string caller)
    {
        var sessions = _orchestrator.EnumerateSessions();
        _auditLogger.Write("INFO", "IPC_LIST_SESSIONS", caller, $"count={sessions.Count}");
        return IpcResponse.Success(requestId, sessions);
    }

    private IpcResponse HandleRegisterSeatAgent(IpcRequest request, string caller)
    {
        if (!_engineHost.ConsentService.IsConsentValid())
        {
            _auditLogger.Write("SECURITY", "AGENT_BLOCKED_NO_CONSENT", caller, "Blocked register_seat_agent: consent not granted.");
            return IpcResponse.Failure(request.RequestId, "CONSENT_REQUIRED", "Explicit user consent must be granted before launching seat agents.");
        }

        if (request.Payload is null)
        {
            return IpcResponse.Failure(request.RequestId, "MISSING_PAYLOAD", "RegisterSeatAgentRequest payload is required.");
        }

        RegisterSeatAgentRequest? req = request.Payload.Value.Deserialize<RegisterSeatAgentRequest>(IpcProtocol.JsonOptions);
        if (req is null)
        {
            return IpcResponse.Failure(request.RequestId, "INVALID_PAYLOAD", "Could not parse RegisterSeatAgentRequest.");
        }

        LaunchResultDto result = _orchestrator.RegisterAndStartSeatAgent(req, caller);
        return result.Launched
            ? IpcResponse.Success(request.RequestId, result)
            : IpcResponse.Failure(request.RequestId, $"WIN32_{result.Win32Error}", result.Message);
    }

    private IpcResponse HandleListSeatAgents(string requestId, string caller)
    {
        var agents = _orchestrator.ListSeatAgents();
        return IpcResponse.Success(requestId, agents);
    }

    private IpcResponse HandleStopSeatAgent(IpcRequest request, string caller)
    {
        if (request.Payload is null)
        {
            return IpcResponse.Failure(request.RequestId, "MISSING_PAYLOAD", "StopSeatAgentRequest payload is required.");
        }

        StopSeatAgentRequest? req = request.Payload.Value.Deserialize<StopSeatAgentRequest>(IpcProtocol.JsonOptions);
        if (req is null || req.SeatNumber <= 0)
        {
            return IpcResponse.Failure(request.RequestId, "INVALID_PAYLOAD", "Valid seatNumber is required.");
        }

        bool stopped = _orchestrator.StopSeatAgent(req.SeatNumber, caller);
        return IpcResponse.Success(requestId: request.RequestId, data: new { seatNumber = req.SeatNumber, stopped });
    }

    private IpcResponse HandleGetDisplayTopology(string requestId, string caller)
    {
        DisplayTopologyResponse topology = _displayEngine.GetLiveTopology();
        _auditLogger.Write("INFO", "IPC_GET_DISPLAY_TOPOLOGY", caller, $"paths={topology.ActivePathCount}");
        return IpcResponse.Success(requestId, topology);
    }

    private IpcResponse HandleValidateDisplayTopology(IpcRequest request, string caller)
    {
        string mode = "current";
        if (request.Payload is JsonElement elem)
        {
            DisplayTopologyActionRequest? req = elem.Deserialize<DisplayTopologyActionRequest>(IpcProtocol.JsonOptions);
            if (!string.IsNullOrWhiteSpace(req?.Mode)) mode = req.Mode;
        }

        DisplayValidationResponse res = _displayEngine.ValidateMode(mode, caller);
        return IpcResponse.Success(request.RequestId, res);
    }

    private IpcResponse HandleApplyDisplayTopology(IpcRequest request, string caller)
    {
        if (!_engineHost.ConsentService.IsConsentValid())
        {
            _auditLogger.Write("SECURITY", "DISPLAY_BLOCKED_NO_CONSENT", caller, "Blocked apply_display_topology: consent not granted.");
            return IpcResponse.Failure(request.RequestId, "CONSENT_REQUIRED", "Explicit user consent must be granted before modifying display topology.");
        }

        string mode = "current";
        int revertSec = 15;
        if (request.Payload is JsonElement elem)
        {
            DisplayTopologyActionRequest? req = elem.Deserialize<DisplayTopologyActionRequest>(IpcProtocol.JsonOptions);
            if (req is not null)
            {
                if (!string.IsNullOrWhiteSpace(req.Mode)) mode = req.Mode;
                revertSec = req.AutoRevertSeconds;
            }
        }

        DisplayApplyResponse res = _displayEngine.ApplyWithAutoRevert(mode, revertSec, caller);
        return res.Applied
            ? IpcResponse.Success(request.RequestId, res)
            : IpcResponse.Failure(request.RequestId, $"CCD_{res.Win32Error}", res.Message);
    }

    private IpcResponse HandleConfirmDisplayChange(string requestId, string caller)
    {
        var (confirmed, message) = _displayEngine.ConfirmPendingChange(caller);
        return confirmed
            ? IpcResponse.Success(requestId, new { confirmed, message })
            : IpcResponse.Failure(requestId, "NO_PENDING_CHANGE", message);
    }

    private IpcResponse HandleRevertDisplayChange(string requestId, string caller)
    {
        var (reverted, err, message) = _displayEngine.RevertNow(caller, "MANUAL");
        return reverted
            ? IpcResponse.Success(requestId, new { reverted, message })
            : IpcResponse.Failure(requestId, err == 0 ? "NO_SNAPSHOT" : $"CCD_{err}", message);
    }

    private IpcResponse HandleGetInputTopology(string requestId, string caller)
    {
        InputTopologyResponse topo = _inputEngine.GetTopology();
        _auditLogger.Write("INFO", "IPC_GET_INPUT_TOPOLOGY", caller, $"kb={topo.KeyboardCount} mouse={topo.MouseCount}");
        return IpcResponse.Success(requestId, topo);
    }

    private IpcResponse HandleBindSeatInput(IpcRequest request, string caller)
    {
        if (!_engineHost.ConsentService.IsConsentValid())
        {
            _auditLogger.Write("SECURITY", "INPUT_BLOCKED_NO_CONSENT", caller, "Blocked bind_seat_input: consent not granted.");
            return IpcResponse.Failure(request.RequestId, "CONSENT_REQUIRED", "Explicit user consent must be granted before binding seat inputs.");
        }

        if (request.Payload is null)
        {
            return IpcResponse.Failure(request.RequestId, "MISSING_PAYLOAD", "BindSeatInputRequest payload is required.");
        }

        BindSeatInputRequest? req = request.Payload.Value.Deserialize<BindSeatInputRequest>(IpcProtocol.JsonOptions);
        if (req is null)
        {
            return IpcResponse.Failure(request.RequestId, "INVALID_PAYLOAD", "Could not parse BindSeatInputRequest.");
        }

        var (ok, errorCode, message) = _inputEngine.BindSeatInput(req, caller);
        return ok
            ? IpcResponse.Success(request.RequestId, new { bound = true, seatNumber = req.SeatNumber, message })
            : IpcResponse.Failure(request.RequestId, errorCode, message);
    }

    private IpcResponse HandleUnbindSeatInput(IpcRequest request, string caller)
    {
        if (request.Payload is null)
        {
            return IpcResponse.Failure(request.RequestId, "MISSING_PAYLOAD", "UnbindSeatInputRequest payload is required.");
        }

        UnbindSeatInputRequest? req = request.Payload.Value.Deserialize<UnbindSeatInputRequest>(IpcProtocol.JsonOptions);
        if (req is null || req.SeatNumber <= 0)
        {
            return IpcResponse.Failure(request.RequestId, "INVALID_PAYLOAD", "Valid seatNumber is required.");
        }

        bool unbound = _inputEngine.UnbindSeatInput(req.SeatNumber, caller);
        return IpcResponse.Success(request.RequestId, new { seatNumber = req.SeatNumber, unbound });
    }

    private IpcResponse HandleGetHyperVUsbSpec(string requestId, string caller)
    {
        HyperVUsbBindingSpecResponse spec = _inputEngine.BuildHyperVUsbBindingSpec();
        _auditLogger.Write("INFO", "IPC_GET_HYPERV_USB_SPEC", caller, $"seats={spec.SeatSpecs.Count}");
        return IpcResponse.Success(requestId, spec);
    }

    private IpcResponse HandleGetSafetyState(string requestId, string caller)
    {
        return IpcResponse.Success(requestId, _isolationEngine.GetSafetyState());
    }

    private IpcResponse HandleProvisionStudentFolder(IpcRequest request, string caller)
    {
        if (!_engineHost.ConsentService.IsConsentValid())
        {
            _auditLogger.Write("SECURITY", "ACL_BLOCKED_NO_CONSENT", caller, "Blocked provision_student_folder: consent not granted.");
            return IpcResponse.Failure(request.RequestId, "CONSENT_REQUIRED", "Explicit user consent must be granted before modifying folder ACLs.");
        }

        if (request.Payload is null)
        {
            return IpcResponse.Failure(request.RequestId, "MISSING_PAYLOAD", "ProvisionStudentFolderRequest payload is required.");
        }

        ProvisionStudentFolderRequest? req = request.Payload.Value.Deserialize<ProvisionStudentFolderRequest>(IpcProtocol.JsonOptions);
        if (req is null)
        {
            return IpcResponse.Failure(request.RequestId, "INVALID_PAYLOAD", "Could not parse ProvisionStudentFolderRequest.");
        }

        FolderActionResponse res = _isolationEngine.ProvisionStudentFolder(req, caller);
        return res.Ok
            ? IpcResponse.Success(request.RequestId, res)
            : IpcResponse.Failure(request.RequestId, "FOLDER_PROVISION_FAILED", res.Message);
    }

    private IpcResponse HandleResetStudentFolder(IpcRequest request, string caller)
    {
        if (!_engineHost.ConsentService.IsConsentValid())
        {
            _auditLogger.Write("SECURITY", "RESET_BLOCKED_NO_CONSENT", caller, "Blocked reset_student_folder: consent not granted.");
            return IpcResponse.Failure(request.RequestId, "CONSENT_REQUIRED", "Explicit user consent must be granted before resetting student folders.");
        }

        if (request.Payload is null)
        {
            return IpcResponse.Failure(request.RequestId, "MISSING_PAYLOAD", "ResetStudentFolderRequest payload is required.");
        }

        ResetStudentFolderRequest? req = request.Payload.Value.Deserialize<ResetStudentFolderRequest>(IpcProtocol.JsonOptions);
        if (req is null)
        {
            return IpcResponse.Failure(request.RequestId, "INVALID_PAYLOAD", "Could not parse ResetStudentFolderRequest.");
        }

        FolderActionResponse res = _isolationEngine.ResetStudentFolder(req, caller);
        return res.Ok
            ? IpcResponse.Success(request.RequestId, res)
            : IpcResponse.Failure(request.RequestId, "FOLDER_RESET_FAILED", res.Message);
    }

    private IpcResponse HandleClearSafeBypass(string requestId, string caller)
    {
        _isolationEngine.ClearSafeBypass(caller);
        return IpcResponse.Success(requestId, _isolationEngine.GetSafetyState());
    }

    private IpcResponse HandleEmergencyRestore(string requestId, string caller)
    {
        // Safety override: Emergency Restore is ALWAYS allowed even without consent.
        int stoppedAgents = _orchestrator.ListSeatAgents().Count;
        _orchestrator.StopAll();

        var (displayReverted, _, _) = _displayEngine.RevertNow(caller, "AUTO");

        int unboundSeats = 0;
        foreach (var b in _inputEngine.GetTopology().SeatBindings)
        {
            if (_inputEngine.UnbindSeatInput(b.SeatNumber, caller)) unboundSeats++;
        }

        _engineHost.ConsentService.RevokeConsent();
        _isolationEngine.MarkEmergencyRestore(caller);

        var resp = new EmergencyRestoreResponse(
            Restored: true,
            StoppedSeatAgents: stoppedAgents,
            DisplayReverted: displayReverted,
            UnboundInputSeats: unboundSeats,
            ConsentRevoked: true,
            SafeBypassEnabled: true,
            Message: "Emergency Restore complete. All seat agents stopped, consent revoked, and Safe Bypass Mode enabled.");
        return IpcResponse.Success(requestId, resp);
    }
}
