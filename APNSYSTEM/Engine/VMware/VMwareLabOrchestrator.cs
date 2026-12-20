using System.IO;
using APNSYSTEM.Engine.Services;
using APNSYSTEM.Models;
using APNSYSTEM.Services;

namespace APNSYSTEM.Engine.VMware;

public sealed record SeatOrchestrationReport(
    int SeatNumber,
    string SeatName,
    bool Ok,
    string Step,
    string Message);

/// <summary>
/// High-level multi-seat VMware lab orchestrator combining SeatConfig, Raw Input VID:PID bindings,
/// MonitorBounds auto-placement, snapshot baseline reset, and linked clone provisioning.
/// </summary>
public sealed class VMwareLabOrchestrator
{
    private readonly VMwareSeatService _vmware = new();
    private readonly DeviceService _devices = new();

    public VMwareSeatService Service => _vmware;

    public IReadOnlyList<SeatOrchestrationReport> ApplyUsbAndHardeningToAllVmSeats(IReadOnlyList<SeatConfig> seats)
    {
        var reports = new List<SeatOrchestrationReport>();
        foreach (SeatConfig seat in seats.Where(s => s.IsEnabled && !string.IsNullOrWhiteSpace(s.VmwareVmxPath)))
        {
            var bindings = _vmware.BuildUsbBindingsForSeat(seat, seats);
            var collision = bindings.FirstOrDefault(b => b.HasModelCollisionWarning);
            if (collision is not null)
            {
                reports.Add(new SeatOrchestrationReport(
                    seat.SeatNumber,
                    seat.Name,
                    Ok: false,
                    Step: "USB_COLLISION_CHECK",
                    Message: $"Duplicate {collision.DeviceKind} model VID_{collision.VendorId}&PID_{collision.ProductId} detected on another seat. Use different USB models or manual port-path rule in .vmx."));
                continue;
            }

            var pairs = seat.UsbPassthroughEnabled
                ? bindings.Select(b => (b.VendorId, b.ProductId)).ToList()
                : [];

            VMwareActionResult res = _vmware.ApplySeatConfigurationToVmx(
                seat.VmwareVmxPath!,
                $"APNSYSTEM - {seat.Name}",
                pairs,
                fullScreenAtPowerOn: seat.VmAutoFullScreen,
                hardenForStudent: seat.HardenVmForStudent);

            reports.Add(new SeatOrchestrationReport(
                seat.SeatNumber,
                seat.Name,
                res.Ok,
                "APPLY_VMX",
                res.Ok ? res.Output : res.Error));
        }

        return reports;
    }

    public async Task<SeatOrchestrationReport> StartSingleVmSeatAsync(
        SeatConfig seat,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(seat.VmwareVmxPath))
        {
            return new SeatOrchestrationReport(seat.SeatNumber, seat.Name, false, "NO_VMX", "No .vmx file assigned to this seat.");
        }

        IReadOnlyList<MonitorBounds> monitors = _devices.GetMonitorBounds();
        MonitorBounds? targetMon = null;
        if (!string.IsNullOrWhiteSpace(seat.MonitorDeviceName))
        {
            targetMon = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, seat.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
        }

        onProgress?.Invoke($"Starting {seat.Name} ({System.IO.Path.GetFileName(seat.VmwareVmxPath)})...");

        if (targetMon is not null)
        {
            VMwareActionResult res = await _vmware.LaunchOnMonitorAsync(seat.VmwareVmxPath, targetMon, startIfStopped: true, ct).ConfigureAwait(false);
            return new SeatOrchestrationReport(seat.SeatNumber, seat.Name, res.Ok, "START_AND_PLACE", res.Ok ? res.Output : res.Error);
        }
        else
        {
            VMwareActionResult res = await _vmware.StartVmAsync(seat.VmwareVmxPath, showGui: true, ct).ConfigureAwait(false);
            return new SeatOrchestrationReport(seat.SeatNumber, seat.Name, res.Ok, "START_GUI", res.Ok ? "VM started (no monitor assigned)." : res.Error);
        }
    }

    public async Task<SeatOrchestrationReport> StopSingleVmSeatAsync(
        SeatConfig seat,
        bool soft = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(seat.VmwareVmxPath))
        {
            return new SeatOrchestrationReport(seat.SeatNumber, seat.Name, false, "NO_VMX", "No .vmx file assigned.");
        }

        VMwareActionResult res = await _vmware.StopVmAsync(seat.VmwareVmxPath, soft, ct).ConfigureAwait(false);
        return new SeatOrchestrationReport(seat.SeatNumber, seat.Name, res.Ok, "STOP_VM", res.Ok ? "Stopped cleanly." : res.Error);
    }

    public async Task<IReadOnlyList<SeatOrchestrationReport>> StartAllVmSeatsAsync(
        IReadOnlyList<SeatConfig> seats,
        Action<string>? onProgress = null,
        int delayBetweenSeatsSeconds = 6,
        CancellationToken ct = default)
    {
        var vmSeats = seats
            .Where(s => s.IsEnabled && !string.IsNullOrWhiteSpace(s.VmwareVmxPath))
            .OrderBy(s => s.SeatNumber)
            .ToList();

        var reports = new List<SeatOrchestrationReport>();
        for (int i = 0; i < vmSeats.Count; i++)
        {
            SeatConfig seat = vmSeats[i];
            onProgress?.Invoke($"[{i + 1}/{vmSeats.Count}] Launching {seat.Name} on {seat.MonitorDeviceName ?? "auto monitor"}...");

            SeatOrchestrationReport rep = await StartSingleVmSeatAsync(seat, onProgress, ct).ConfigureAwait(false);
            reports.Add(rep);

            // Wait cleanly between seats so disk I/O, window creation, and USB init never collide!
            if (i < vmSeats.Count - 1 && delayBetweenSeatsSeconds > 0)
            {
                for (int sec = delayBetweenSeatsSeconds; sec > 0; sec--)
                {
                    onProgress?.Invoke($"[{i + 1}/{vmSeats.Count}] {seat.Name} ready — waiting {sec}s before starting next seat...");
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
            }
        }

        return reports;
    }

    public async Task<IReadOnlyList<SeatOrchestrationReport>> StopAllVmSeatsAsync(
        IReadOnlyList<SeatConfig> seats,
        bool soft = true,
        CancellationToken ct = default)
    {
        var reports = new List<SeatOrchestrationReport>();
        foreach (SeatConfig seat in seats.Where(s => !string.IsNullOrWhiteSpace(s.VmwareVmxPath)).OrderBy(s => s.SeatNumber))
        {
            VMwareActionResult res = await _vmware.StopVmAsync(seat.VmwareVmxPath!, soft, ct).ConfigureAwait(false);
            reports.Add(new SeatOrchestrationReport(seat.SeatNumber, seat.Name, res.Ok, "STOP_VM", res.Ok ? "Stopped cleanly." : res.Error));
        }
        return reports;
    }

    public async Task<SeatOrchestrationReport> ResetSeatToBaselineAsync(SeatConfig seat, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(seat.VmwareVmxPath))
        {
            return new SeatOrchestrationReport(seat.SeatNumber, seat.Name, false, "RESET", "No .vmx assigned to this seat.");
        }

        string snap = string.IsNullOrWhiteSpace(seat.BaselineSnapshotName) ? "CleanBaseline" : seat.BaselineSnapshotName;
        VMwareActionResult res = await _vmware.RevertToSnapshotAsync(seat.VmwareVmxPath, snap, ct).ConfigureAwait(false);
        return new SeatOrchestrationReport(
            seat.SeatNumber,
            seat.Name,
            res.Ok,
            "REVERT_SNAPSHOT",
            res.Ok ? $"Reverted {seat.Name} to snapshot '{snap}'." : res.Error);
    }

    public async Task<SeatOrchestrationReport> ProvisionLinkedCloneForSeatAsync(
        string baseVmxPath,
        SeatConfig targetSeat,
        string clonesRootDir,
        string snapshotName = "CleanBaseline",
        CancellationToken ct = default)
    {
        string cloneFolder = Path.Combine(clonesRootDir, $"Seat{targetSeat.SeatNumber}");
        string cloneName = $"APNSYSTEM-Seat{targetSeat.SeatNumber}";
        string cloneVmx = Path.Combine(cloneFolder, $"{cloneName}.vmx");

        VMwareActionResult res = await _vmware.CreateLinkedCloneAsync(baseVmxPath, cloneVmx, cloneName, snapshotName, ct).ConfigureAwait(false);
        if (!res.Ok)
        {
            return new SeatOrchestrationReport(targetSeat.SeatNumber, targetSeat.Name, false, "LINKED_CLONE", res.Error);
        }

        targetSeat.VmwareVmxPath = cloneVmx;
        targetSeat.BaselineSnapshotName = snapshotName;

        return new SeatOrchestrationReport(targetSeat.SeatNumber, targetSeat.Name, true, "LINKED_CLONE", $"Created thin linked clone at {cloneVmx}");
    }
}
