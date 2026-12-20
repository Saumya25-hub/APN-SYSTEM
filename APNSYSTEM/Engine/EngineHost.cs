using System.IO;
using System.Text.Json;
using APNSYSTEM.Engine.Models;
using APNSYSTEM.Engine.Services;

namespace APNSYSTEM.Engine;

/// <summary>
/// Central façade for the APNSYSTEM Engine (Phase E0: Scan + Consent Gate + Backend Selection).
/// </summary>
public sealed class EngineHost
{
    public const string EngineVersion = "0.3.0-E0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public OsCapabilityScanner Scanner { get; } = new();
    public PermissionConsentService ConsentService { get; } = new();
    public EngineBackendSelector BackendSelector { get; } = new();

    public EngineDiagnosticBundle RunDiagnosticScan(int extraUsbDisplayAdapters = 0)
    {
        var cap = Scanner.Scan();
        var consent = ConsentService.LoadConsent();
        bool consentOk = ConsentService.IsConsentValid(consent);
        var verdict = BackendSelector.Evaluate(cap, consentOk, extraUsbDisplayAdapters);

        ConsentService.AppendAudit(
            $"ENGINE_SCAN os=\"{cap.Caption}\" build={cap.BuildNumber}.{cap.UpdateBuildRevision} backend={verdict.RecommendedBackend} consent={consentOk} elevated={cap.IsElevatedAdmin}");

        return new EngineDiagnosticBundle(
            GeneratedAt: DateTimeOffset.Now,
            EngineVersion: EngineVersion,
            ManifestVersion: PermissionConsentService.CurrentManifestVersion,
            Capability: cap,
            Consent: consent,
            Verdict: verdict);
    }

    public string WriteDiagnosticBundle(EngineDiagnosticBundle bundle, string? outputPath = null)
    {
        string target = outputPath ?? Path.Combine(ConsentService.StorageDirectory, "engine-scan.json");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, JsonSerializer.Serialize(bundle, JsonOptions));
        ConsentService.AppendAudit($"DIAGNOSTIC_EXPORTED path=\"{target}\"");
        return target;
    }
}
