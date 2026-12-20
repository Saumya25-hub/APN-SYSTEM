using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using APNSYSTEM.Engine.Ipc;
using APNSYSTEM.Models;
using APNSYSTEM.Services;

namespace APNSYSTEM.Service.Services;

/// <summary>
/// Phase E4 — Input Routing Backend.
/// Manages per-seat Raw Input device bindings, O(1) event routing lookup,
/// hot-plug drift detection (per-seat fault isolation), and Hyper-V USB binding specs.
/// NOTE: On a single Windows desktop, user-mode Raw Input can identify/route cooperative events
/// inside APNSYSTEM-managed apps; true OS-level kbdclass/mouclass separation requires either
/// per-seat Hyper-V VMs or a Microsoft Partner Center-signed KMDF filter driver.
/// </summary>
public sealed partial class InputRoutingEngine
{
    private sealed class SeatBindingEntry
    {
        public required int SeatNumber { get; init; }
        public string? KeyboardDeviceId { get; set; }
        public string? MouseDeviceId { get; set; }
        public bool KeyboardOnline { get; set; }
        public bool MouseOnline { get; set; }
        public string Status { get; set; } = "Unbound";
        public long KeyboardEventsRouted;
        public long MouseEventsRouted;
    }

    private readonly DeviceService _deviceService = new();
    private readonly AuditLogger _auditLogger;
    private readonly object _lock = new();

    private readonly ConcurrentDictionary<int, SeatBindingEntry> _seatBindings = new();
    private readonly ConcurrentDictionary<string, int> _keyboardRoute = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _mouseRoute = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> _lastKeyboards = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _lastMice = new(StringComparer.OrdinalIgnoreCase);
    private bool _baselineCaptured;

    public InputRoutingEngine(AuditLogger auditLogger)
    {
        _auditLogger = auditLogger;
    }

    public InputTopologyResponse GetTopology()
    {
        var (keyboards, mice) = _deviceService.GetRawInputDevices();
        var kbSet = new HashSet<string>(keyboards.Select(k => k.DeviceName), StringComparer.OrdinalIgnoreCase);
        var mouseSet = new HashSet<string>(mice.Select(m => m.DeviceName), StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            UpdateSeatOnlineStates(kbSet, mouseSet, emitAudit: false);

            var kbDtos = keyboards.Select(k =>
            {
                var (vid, pid) = ParseVidPid(k.DeviceName);
                int? seat = _keyboardRoute.TryGetValue(k.DeviceName, out int s) ? s : null;
                return new InputDeviceDescriptorDto("Keyboard", k.DeviceName, vid, pid, seat);
            }).ToList();

            var mouseDtos = mice.Select(m =>
            {
                var (vid, pid) = ParseVidPid(m.DeviceName);
                int? seat = _mouseRoute.TryGetValue(m.DeviceName, out int s) ? s : null;
                return new InputDeviceDescriptorDto("Mouse", m.DeviceName, vid, pid, seat);
            }).ToList();

            var bindingDtos = _seatBindings.Values
                .OrderBy(b => b.SeatNumber)
                .Select(b => new SeatInputBindingDto(
                    b.SeatNumber,
                    b.KeyboardDeviceId,
                    b.MouseDeviceId,
                    b.KeyboardOnline,
                    b.MouseOnline,
                    b.Status,
                    Interlocked.Read(ref b.KeyboardEventsRouted),
                    Interlocked.Read(ref b.MouseEventsRouted)))
                .ToList();

            return new InputTopologyResponse(DateTimeOffset.Now, kbDtos.Count, mouseDtos.Count, kbDtos, mouseDtos, bindingDtos);
        }
    }

    public (bool Ok, string ErrorCode, string Message) BindSeatInput(BindSeatInputRequest request, string caller)
    {
        if (request.SeatNumber <= 0)
        {
            return (false, "INVALID_SEAT", "SeatNumber must be >= 1.");
        }

        if (string.IsNullOrWhiteSpace(request.KeyboardDeviceId) && string.IsNullOrWhiteSpace(request.MouseDeviceId))
        {
            return (false, "EMPTY_BINDING", "Provide at least KeyboardDeviceId or MouseDeviceId.");
        }

        lock (_lock)
        {
            // Enforce strict anti-conflict: one physical device cannot belong to two seats
            if (!string.IsNullOrWhiteSpace(request.KeyboardDeviceId) &&
                _keyboardRoute.TryGetValue(request.KeyboardDeviceId, out int kbOwner) &&
                kbOwner != request.SeatNumber)
            {
                _auditLogger.Write("WARN", "INPUT_CONFLICT", caller, $"keyboard already bound to seat={kbOwner} requestedSeat={request.SeatNumber}");
                return (false, "DUPLICATE_DEVICE_CONFLICT", $"Keyboard is already assigned to Seat {kbOwner}.");
            }

            if (!string.IsNullOrWhiteSpace(request.MouseDeviceId) &&
                _mouseRoute.TryGetValue(request.MouseDeviceId, out int mouOwner) &&
                mouOwner != request.SeatNumber)
            {
                _auditLogger.Write("WARN", "INPUT_CONFLICT", caller, $"mouse already bound to seat={mouOwner} requestedSeat={request.SeatNumber}");
                return (false, "DUPLICATE_DEVICE_CONFLICT", $"Mouse is already assigned to Seat {mouOwner}.");
            }

            var entry = _seatBindings.GetOrAdd(request.SeatNumber, n => new SeatBindingEntry { SeatNumber = n });

            if (!string.IsNullOrWhiteSpace(entry.KeyboardDeviceId))
                _keyboardRoute.TryRemove(entry.KeyboardDeviceId, out _);
            if (!string.IsNullOrWhiteSpace(entry.MouseDeviceId))
                _mouseRoute.TryRemove(entry.MouseDeviceId, out _);

            if (!string.IsNullOrWhiteSpace(request.KeyboardDeviceId))
            {
                entry.KeyboardDeviceId = request.KeyboardDeviceId;
                _keyboardRoute[request.KeyboardDeviceId] = request.SeatNumber;
            }

            if (!string.IsNullOrWhiteSpace(request.MouseDeviceId))
            {
                entry.MouseDeviceId = request.MouseDeviceId;
                _mouseRoute[request.MouseDeviceId] = request.SeatNumber;
            }

            var (keyboards, mice) = _deviceService.GetRawInputDevices();
            UpdateSeatOnlineStates(
                new HashSet<string>(keyboards.Select(k => k.DeviceName), StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(mice.Select(m => m.DeviceName), StringComparer.OrdinalIgnoreCase),
                emitAudit: false);

            _auditLogger.Write("INFO", "INPUT_BOUND", caller, $"seat={request.SeatNumber} hasKb={!string.IsNullOrWhiteSpace(entry.KeyboardDeviceId)} hasMouse={!string.IsNullOrWhiteSpace(entry.MouseDeviceId)} status={entry.Status}");
            return (true, string.Empty, $"Seat {request.SeatNumber} input binding updated ({entry.Status}).");
        }
    }

    public bool UnbindSeatInput(int seatNumber, string caller)
    {
        lock (_lock)
        {
            if (!_seatBindings.TryRemove(seatNumber, out SeatBindingEntry? removed))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(removed.KeyboardDeviceId))
                _keyboardRoute.TryRemove(removed.KeyboardDeviceId, out _);
            if (!string.IsNullOrWhiteSpace(removed.MouseDeviceId))
                _mouseRoute.TryRemove(removed.MouseDeviceId, out _);

            _auditLogger.Write("INFO", "INPUT_UNBOUND", caller, $"seat={seatNumber}");
            return true;
        }
    }

    /// <summary>
    /// O(1) lookup resolving a raw physical device event to its owning SeatNumber.
    /// </summary>
    public int? ResolveEventSeat(bool isKeyboard, string deviceId)
    {
        var map = isKeyboard ? _keyboardRoute : _mouseRoute;
        if (!map.TryGetValue(deviceId, out int seatNumber))
        {
            return null;
        }

        if (_seatBindings.TryGetValue(seatNumber, out SeatBindingEntry? entry))
        {
            if (isKeyboard)
                Interlocked.Increment(ref entry.KeyboardEventsRouted);
            else
                Interlocked.Increment(ref entry.MouseEventsRouted);
        }

        return seatNumber;
    }

    public void PollDeviceChanges()
    {
        var (keyboards, mice) = _deviceService.GetRawInputDevices();
        var kbSet = new HashSet<string>(keyboards.Select(k => k.DeviceName), StringComparer.OrdinalIgnoreCase);
        var mouseSet = new HashSet<string>(mice.Select(m => m.DeviceName), StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            if (!_baselineCaptured)
            {
                _lastKeyboards = kbSet;
                _lastMice = mouseSet;
                _baselineCaptured = true;
                UpdateSeatOnlineStates(kbSet, mouseSet, emitAudit: false);
                _auditLogger.Write("INFO", "INPUT_BASELINE_CAPTURED", "SYSTEM", $"keyboards={kbSet.Count} mice={mouseSet.Count}");
                return;
            }

            foreach (string added in kbSet.Except(_lastKeyboards, StringComparer.OrdinalIgnoreCase))
                _auditLogger.Write("INFO", "INPUT_DEVICE_ATTACHED", "SYSTEM", $"type=Keyboard id={ShortId(added)}");
            foreach (string removed in _lastKeyboards.Except(kbSet, StringComparer.OrdinalIgnoreCase))
                _auditLogger.Write("WARN", "INPUT_DEVICE_REMOVED", "SYSTEM", $"type=Keyboard id={ShortId(removed)}");

            foreach (string added in mouseSet.Except(_lastMice, StringComparer.OrdinalIgnoreCase))
                _auditLogger.Write("INFO", "INPUT_DEVICE_ATTACHED", "SYSTEM", $"type=Mouse id={ShortId(added)}");
            foreach (string removed in _lastMice.Except(mouseSet, StringComparer.OrdinalIgnoreCase))
                _auditLogger.Write("WARN", "INPUT_DEVICE_REMOVED", "SYSTEM", $"type=Mouse id={ShortId(removed)}");

            _lastKeyboards = kbSet;
            _lastMice = mouseSet;

            UpdateSeatOnlineStates(kbSet, mouseSet, emitAudit: true);
        }
    }

    public HyperVUsbBindingSpecResponse BuildHyperVUsbBindingSpec()
    {
        InputTopologyResponse topo = GetTopology();
        var specs = new List<HyperVUsbSeatSpecDto>();

        if (topo.SeatBindings.Count > 0)
        {
            foreach (SeatInputBindingDto b in topo.SeatBindings)
            {
                string? kbVp = FormatVidPid(b.KeyboardDeviceId);
                string? mouVp = FormatVidPid(b.MouseDeviceId);
                specs.Add(new HyperVUsbSeatSpecDto(
                    b.SeatNumber,
                    kbVp,
                    mouVp,
                    RecommendedTransport: "HyperV-EnhancedSession-Or-UsbControllerDDA",
                    Notes: "True per-seat OS isolation routes dedicated USB host controller (DDA) or USB/IP device to the seat VM."));
            }
        }
        else
        {
            // Emit auto-discovered candidate seat specs from currently attached physical devices
            int count = Math.Max(topo.KeyboardCount, topo.MouseCount);
            for (int i = 0; i < count; i++)
            {
                string? kbVp = i < topo.Keyboards.Count ? FormatVidPid(topo.Keyboards[i].DeviceId) : null;
                string? mouVp = i < topo.Mice.Count ? FormatVidPid(topo.Mice[i].DeviceId) : null;
                specs.Add(new HyperVUsbSeatSpecDto(
                    SeatNumber: i + 1,
                    KeyboardVidPid: kbVp,
                    MouseVidPid: mouVp,
                    RecommendedTransport: kbVp is not null && mouVp is not null
                        ? "Ready-For-Seat-USB-Mapping"
                        : "Incomplete-Pair-Connect-Missing-Peripheral",
                    Notes: "Discovered from live Raw Input enumeration (unassigned candidate)."));
            }
        }

        return new HyperVUsbBindingSpecResponse(
            GeneratedAt: DateTimeOffset.Now,
            IsolationArchitectureNote: "Single-desktop Windows merges all physical keyboards/mice inside win32k (kbdclass.sys / mouclass.sys). APNSYSTEM supports (1) Hyper-V VM seat isolation with zero custom kernel driver, (2) user-mode Raw Input routing for cooperative seat apps, and (3) optional EV-signed KMDF filter driver for future single-OS native multiseat.",
            KernelFilterRequiredForSingleOs: true,
            SeatSpecs: specs);
    }

    private void UpdateSeatOnlineStates(HashSet<string> kbSet, HashSet<string> mouseSet, bool emitAudit)
    {
        foreach (SeatBindingEntry entry in _seatBindings.Values)
        {
            string prevStatus = entry.Status;
            bool hasKb = !string.IsNullOrWhiteSpace(entry.KeyboardDeviceId);
            bool hasMou = !string.IsNullOrWhiteSpace(entry.MouseDeviceId);

            entry.KeyboardOnline = hasKb && kbSet.Contains(entry.KeyboardDeviceId!);
            entry.MouseOnline = hasMou && mouseSet.Contains(entry.MouseDeviceId!);

            entry.Status = (hasKb, hasMou, entry.KeyboardOnline, entry.MouseOnline) switch
            {
                (false, false, _, _) => "Unbound",
                (true, true, true, true) => "Online",
                (true, false, true, _) => "OnlineKeyboardOnly",
                (false, true, _, true) => "OnlineMouseOnly",
                (true, true, false, false) => "Offline",
                _ => "PartialOffline"
            };

            if (emitAudit && !string.Equals(prevStatus, entry.Status, StringComparison.Ordinal))
            {
                string evt = entry.Status.StartsWith("Online", StringComparison.Ordinal)
                    ? "SEAT_INPUT_RESTORED"
                    : "SEAT_INPUT_OFFLINE";
                _auditLogger.Write(evt == "SEAT_INPUT_OFFLINE" ? "WARN" : "INFO", evt, "SYSTEM", $"seat={entry.SeatNumber} {prevStatus} -> {entry.Status}");
            }
        }
    }

    public static (string? VendorId, string? ProductId) ParseVidPid(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return (null, null);
        Match m = VidPidRegex().Match(deviceId);
        return m.Success ? (m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant()) : (null, null);
    }

    private static string? FormatVidPid(string? deviceId)
    {
        var (vid, pid) = ParseVidPid(deviceId);
        return vid is not null && pid is not null ? $"VID_{vid}&PID_{pid}" : null;
    }

    private static string ShortId(string id) => id.Length <= 48 ? id : id[..24] + "..." + id[^20..];

    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled)]
    private static partial Regex VidPidRegex();
}
