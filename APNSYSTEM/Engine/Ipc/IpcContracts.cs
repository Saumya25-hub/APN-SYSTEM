using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace APNSYSTEM.Engine.Ipc;

public static class IpcProtocol
{
    public const string PipeName = "APNSYSTEM.Engine.v1";
    public const int ProtocolVersion = 1;
    public const int MaxFrameBytes = 1024 * 1024; // 1 MiB anti-DoS cap

    public const string ProductionSddl = "D:P(A;;GA;;;SY)(A;;GA;;;BA)";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static async Task WriteFrameAsync<T>(Stream stream, T payload, CancellationToken ct = default)
    {
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        if (jsonBytes.Length > MaxFrameBytes)
        {
            throw new InvalidOperationException($"IPC frame size {jsonBytes.Length} exceeds max {MaxFrameBytes} bytes.");
        }

        byte[] lengthPrefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lengthPrefix, jsonBytes.Length);

        await stream.WriteAsync(lengthPrefix, ct).ConfigureAwait(false);
        await stream.WriteAsync(jsonBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T?> ReadFrameAsync<T>(Stream stream, CancellationToken ct = default)
    {
        byte[] lengthPrefix = new byte[4];
        int headerRead = await ReadExactAsync(stream, lengthPrefix, ct).ConfigureAwait(false);
        if (headerRead == 0)
        {
            return default;
        }
        if (headerRead < 4)
        {
            throw new EndOfStreamException("Truncated IPC frame header.");
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(lengthPrefix);
        if (length <= 0 || length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid IPC frame length: {length}.");
        }

        byte[] payload = new byte[length];
        int bodyRead = await ReadExactAsync(stream, payload, ct).ConfigureAwait(false);
        if (bodyRead < length)
        {
            throw new EndOfStreamException("Truncated IPC frame payload.");
        }

        return JsonSerializer.Deserialize<T>(payload, JsonOptions);
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            totalRead += read;
        }
        return totalRead;
    }
}

public static class IpcCommands
{
    public const string Ping = "ping";
    public const string GetStatus = "get_status";
    public const string RunScan = "run_scan";
    public const string GetConsentManifest = "get_consent_manifest";
    public const string GrantConsent = "grant_consent";
    public const string RevokeConsent = "revoke_consent";
    public const string GetAuditTail = "get_audit_tail";
    public const string ApplyEngineConfig = "apply_engine_config";

    // Phase E2 — Session & Process Orchestrator
    public const string ListSessions = "list_sessions";
    public const string RegisterSeatAgent = "register_seat_agent";
    public const string ListSeatAgents = "list_seat_agents";
    public const string StopSeatAgent = "stop_seat_agent";

    // Phase E3 — Display Topology Engine (CCD)
    public const string GetDisplayTopology = "get_display_topology";
    public const string ValidateDisplayTopology = "validate_display_topology";
    public const string ApplyDisplayTopology = "apply_display_topology";
    public const string ConfirmDisplayChange = "confirm_display_change";
    public const string RevertDisplayChange = "revert_display_change";

    // Phase E4 — Input Routing Backend
    public const string GetInputTopology = "get_input_topology";
    public const string BindSeatInput = "bind_seat_input";
    public const string UnbindSeatInput = "unbind_seat_input";
    public const string GetHyperVUsbSpec = "get_hyperv_usb_spec";

    // Phase E5 — Student Lock, NTFS ACL Isolation & Emergency Restore
    public const string GetSafetyState = "get_safety_state";
    public const string ProvisionStudentFolder = "provision_student_folder";
    public const string ResetStudentFolder = "reset_student_folder";
    public const string ClearSafeBypass = "clear_safe_bypass";
    public const string EmergencyRestore = "emergency_restore";
}

public sealed record IpcRequest(
    int ProtocolVersion,
    string RequestId,
    string Command,
    JsonElement? Payload = null);

public sealed record IpcResponse(
    int ProtocolVersion,
    string RequestId,
    bool Ok,
    string? ErrorCode,
    string? ErrorMessage,
    JsonElement? Data = null)
{
    public static IpcResponse Success(string requestId, object? data = null)
    {
        JsonElement? element = data is null
            ? null
            : JsonSerializer.SerializeToElement(data, IpcProtocol.JsonOptions);
        return new IpcResponse(IpcProtocol.ProtocolVersion, requestId, true, null, null, element);
    }

    public static IpcResponse Failure(string requestId, string errorCode, string errorMessage)
        => new(IpcProtocol.ProtocolVersion, requestId, false, errorCode, errorMessage, null);
}

public sealed record PingResponse(
    string EngineVersion,
    int ProtocolVersion,
    int ProcessId,
    int SessionId,
    bool RunningAsService,
    string PipeSecurityMode,
    double UptimeSeconds);

public sealed record EngineServiceStatusResponse(
    bool IsElevated,
    bool ConsentValid,
    string ManifestVersion,
    string RecommendedBackend,
    int EstimatedSafeSeats,
    DateTimeOffset? LastScanAt,
    string AuditLogPath);

public sealed record ConsentManifestResponse(
    string ManifestVersion,
    string ManifestSha256,
    IReadOnlyList<APNSYSTEM.Engine.Models.PermissionItem> Permissions);

public sealed record GrantConsentRequest(
    string ManifestVersion,
    string ManifestSha256,
    IReadOnlyList<string>? ApprovedScopes = null);

public sealed record AuditTailRequest(int LineCount = 50);

public sealed record AuditTailResponse(
    string AuditLogPath,
    IReadOnlyList<string> Lines);

public sealed record RegisterSeatAgentRequest(
    int SeatNumber,
    int SessionId,
    string ExecutablePath,
    string? Arguments = null,
    bool AutoRestart = true);

public sealed record StopSeatAgentRequest(int SeatNumber);

public sealed record SeatAgentStatusDto(
    int SeatNumber,
    int SessionId,
    string ExecutablePath,
    string State,
    int? ProcessId,
    int RestartCount,
    int ConsecutiveFailures,
    DateTimeOffset? LastStartedAt,
    string? LastError);

public sealed record LaunchResultDto(
    bool Launched,
    int? ProcessId,
    int Win32Error,
    string Message);

public sealed record DisplayTargetDto(
    string PersistentKey,
    string FriendlyName,
    string SourceGdiName,
    string OutputTechnology,
    uint SourceId,
    uint TargetId,
    uint ConnectorInstance,
    ushort EdidManufactureId,
    ushort EdidProductCodeId,
    string MonitorDevicePath,
    double RefreshRateHz);

public sealed record DisplayTopologyResponse(
    DateTimeOffset CapturedAt,
    int ActivePathCount,
    bool HasPendingRevert,
    DateTimeOffset? RevertDeadline,
    IReadOnlyList<DisplayTargetDto> Targets);

public sealed record DisplayTopologyActionRequest(
    string Mode = "current",
    int AutoRevertSeconds = 15);

public sealed record DisplayValidationResponse(
    bool Valid,
    int Win32Error,
    string Mode,
    string Message);

public sealed record DisplayApplyResponse(
    bool Applied,
    bool PendingConfirmation,
    int AutoRevertSeconds,
    DateTimeOffset? RevertDeadline,
    int Win32Error,
    string Message);

public sealed record InputDeviceDescriptorDto(
    string DeviceType,
    string DeviceId,
    string? VendorId,
    string? ProductId,
    int? AssignedSeatNumber);

public sealed record SeatInputBindingDto(
    int SeatNumber,
    string? KeyboardDeviceId,
    string? MouseDeviceId,
    bool KeyboardOnline,
    bool MouseOnline,
    string Status,
    long KeyboardEventsRouted,
    long MouseEventsRouted);

public sealed record InputTopologyResponse(
    DateTimeOffset CapturedAt,
    int KeyboardCount,
    int MouseCount,
    IReadOnlyList<InputDeviceDescriptorDto> Keyboards,
    IReadOnlyList<InputDeviceDescriptorDto> Mice,
    IReadOnlyList<SeatInputBindingDto> SeatBindings);

public sealed record BindSeatInputRequest(
    int SeatNumber,
    string? KeyboardDeviceId = null,
    string? MouseDeviceId = null);

public sealed record UnbindSeatInputRequest(int SeatNumber);

public sealed record HyperVUsbSeatSpecDto(
    int SeatNumber,
    string? KeyboardVidPid,
    string? MouseVidPid,
    string RecommendedTransport,
    string Notes);

public sealed record HyperVUsbBindingSpecResponse(
    DateTimeOffset GeneratedAt,
    string IsolationArchitectureNote,
    bool KernelFilterRequiredForSingleOs,
    IReadOnlyList<HyperVUsbSeatSpecDto> SeatSpecs);

public sealed record SafetyStateResponse(
    bool SafeBypassMode,
    int ConsecutiveUncleanBoots,
    int MaxUncleanBootsBeforeBypass,
    DateTimeOffset? LastCleanShutdownAt,
    DateTimeOffset? LastEmergencyRestoreAt,
    string BootStatePath);

public sealed record ProvisionStudentFolderRequest(
    string FolderPath,
    string? WindowsUsername = null);

public sealed record ResetStudentFolderRequest(
    string StudentFolderPath,
    string TemplateFolderPath);

public sealed record FolderActionResponse(
    bool Ok,
    string FolderPath,
    string Message);

public sealed record EmergencyRestoreResponse(
    bool Restored,
    int StoppedSeatAgents,
    bool DisplayReverted,
    int UnboundInputSeats,
    bool ConsentRevoked,
    bool SafeBypassEnabled,
    string Message);

public sealed class EngineIpcClient(string pipeName = IpcProtocol.PipeName)
{
    private readonly string _pipeName = pipeName;

    public async Task<IpcResponse> SendAsync(string command, object? payload = null, int timeoutMs = 5000, CancellationToken ct = default)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);

        string requestId = Guid.NewGuid().ToString("N")[..12];
        JsonElement? payloadElement = payload is null
            ? null
            : JsonSerializer.SerializeToElement(payload, IpcProtocol.JsonOptions);

        var request = new IpcRequest(IpcProtocol.ProtocolVersion, requestId, command, payloadElement);
        await IpcProtocol.WriteFrameAsync(pipe, request, ct).ConfigureAwait(false);

        IpcResponse? response = await IpcProtocol.ReadFrameAsync<IpcResponse>(pipe, ct).ConfigureAwait(false);
        return response ?? IpcResponse.Failure(requestId, "EMPTY_RESPONSE", "Service closed pipe without responding.");
    }
}
