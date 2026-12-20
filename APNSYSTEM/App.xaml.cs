using System.IO;
using System.Text.Json;
using System.Windows;
using APNSYSTEM.Engine;
using APNSYSTEM.Engine.Ipc;

namespace APNSYSTEM;

public partial class App : Application
{
    private void Application_Startup(object sender, StartupEventArgs e)
    {
        if (e.Args.Any(a => string.Equals(a, "--engine-scan", StringComparison.OrdinalIgnoreCase)))
        {
            var host = new EngineHost();
            var bundle = host.RunDiagnosticScan();
            string outPath = Path.Combine(AppContext.BaseDirectory, "engine-scan.json");
            host.WriteDiagnosticBundle(bundle, outPath);
            host.WriteDiagnosticBundle(bundle);
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--engine-consent-status", StringComparison.OrdinalIgnoreCase)))
        {
            var host = new EngineHost();
            bool valid = host.ConsentService.IsConsentValid();
            Shutdown(valid ? 0 : 2);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--engine-ping", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var client = new EngineIpcClient();
                IpcResponse resp = client.SendAsync(IpcCommands.Ping, timeoutMs: 3000).GetAwaiter().GetResult();
                string outPath = Path.Combine(AppContext.BaseDirectory, "engine-ping.json");
                File.WriteAllText(outPath, JsonSerializer.Serialize(resp, new JsonSerializerOptions { WriteIndented = true }));
                Shutdown(resp.Ok ? 0 : 3);
            }
            catch (Exception ex)
            {
                string outPath = Path.Combine(AppContext.BaseDirectory, "engine-ping.json");
                File.WriteAllText(outPath, JsonSerializer.Serialize(new { ok = false, error = ex.Message }, new JsonSerializerOptions { WriteIndented = true }));
                Shutdown(3);
            }
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--vmware-selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var svc = new APNSYSTEM.Engine.Services.VMwareSeatService();
            var status = svc.GetStatus();
            string tmpDir = Path.Combine(Path.GetTempPath(), "apn_vmx_selftest");
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
            Directory.CreateDirectory(tmpDir);
            string tmpVmx = Path.Combine(tmpDir, "Seat2Test.vmx");
            File.WriteAllText(tmpVmx,
                ".encoding = \"windows-1252\"\n# Comment preserved\ndisplayName = \"Old\"\nguestOS = \"windows11-64\"\nmemsize = \"4096\"\nnumvcpus = \"2\"\nusb.autoConnect.device0 = \"vid:0000 pid:0000\"\n");

            var patchRes = svc.ApplySeatConfigurationToVmx(
                tmpVmx, "APNSYSTEM - Seat 2",
                [("1A2C", "2124"), ("1C4F", "0048")],
                fullScreenAtPowerOn: true, hardenForStudent: true, memoryMb: 6144, vcpuCount: 2);
            bool backupOk = File.Exists(tmpVmx + ".bak");
            var inspected = svc.InspectVmx(tmpVmx);

            Directory.CreateDirectory(tmpVmx + ".lck");
            var lockRes = svc.ApplySeatConfigurationToVmx(tmpVmx, "Blocked", [("1A2C", "2124")]);

            var s1 = new APNSYSTEM.Models.SeatConfig { SeatNumber = 1, KeyboardDeviceId = @"\\?\HID#VID_1A2C&PID_2124#a" };
            var s2 = new APNSYSTEM.Models.SeatConfig { SeatNumber = 2, KeyboardDeviceId = @"\\?\HID#VID_1A2C&PID_2124#b", MouseDeviceId = @"\\?\HID#VID_1C4F&PID_0048#m" };
            var usbCheck = svc.BuildUsbBindingsForSeat(s2, [s1, s2]);

            string outPath = Path.Combine(AppContext.BaseDirectory, "vmware-selftest.json");
            File.WriteAllText(outPath, JsonSerializer.Serialize(new
            {
                status,
                patchOk = patchRes.Ok,
                patchMessage = patchRes.Output,
                backupOk,
                inspected,
                lockGuardBlocked = !lockRes.Ok,
                lockGuardMessage = lockRes.Error,
                usbCollisionCheck = usbCheck
            }, new JsonSerializerOptions { WriteIndented = true }));

            try { Directory.Delete(tmpDir, true); } catch { }
            Shutdown(patchRes.Ok && backupOk && !lockRes.Ok && status.IsInstalled ? 0 : 4);
            return;
        }

        var mainWindow = new MainWindow();
        mainWindow.Show();
    }
}
