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

        var mainWindow = new MainWindow();
        mainWindow.Show();
    }
}
