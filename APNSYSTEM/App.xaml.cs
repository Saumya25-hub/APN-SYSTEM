using System.IO;
using System.Windows;
using APNSYSTEM.Engine;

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
            host.WriteDiagnosticBundle(bundle); // Also save under %ProgramData%\APNSYSTEM\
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

        var mainWindow = new MainWindow();
        mainWindow.Show();
    }
}
