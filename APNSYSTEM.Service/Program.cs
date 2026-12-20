using APNSYSTEM.Engine;
using APNSYSTEM.Engine.Ipc;
using APNSYSTEM.Service.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

bool consoleMode = args.Any(a => string.Equals(a, "--console", StringComparison.OrdinalIgnoreCase));
bool runningAsService = !consoleMode && !Environment.UserInteractive;
string pipeSecurityMode = consoleMode ? "DEV_CURRENT_USER_ONLY" : "SERVICE_SY_BA_ONLY";

var engineHost = new EngineHost();
var auditLogger = new AuditLogger(engineHost.ConsentService.AuditLogPath);
var isolationEngine = new StudentIsolationEngine(auditLogger, engineHost.ConsentService.StorageDirectory);
isolationEngine.RecordStartup();

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

if (!consoleMode)
{
    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "APNSYSTEM.Engine";
    });
}

builder.Services.AddSingleton(engineHost);
builder.Services.AddSingleton(auditLogger);
builder.Services.AddSingleton(isolationEngine);
builder.Services.AddSingleton<SessionProcessOrchestrator>();
builder.Services.AddSingleton<InputRoutingEngine>();
builder.Services.AddSingleton(sp => new DisplayTopologyEngine(
    sp.GetRequiredService<AuditLogger>(),
    sp.GetRequiredService<EngineHost>().ConsentService.StorageDirectory));
builder.Services.AddSingleton(sp => new EngineCommandDispatcher(
    sp.GetRequiredService<EngineHost>(),
    sp.GetRequiredService<AuditLogger>(),
    sp.GetRequiredService<SessionProcessOrchestrator>(),
    sp.GetRequiredService<DisplayTopologyEngine>(),
    sp.GetRequiredService<InputRoutingEngine>(),
    sp.GetRequiredService<StudentIsolationEngine>(),
    runningAsService,
    pipeSecurityMode));
builder.Services.AddHostedService<SessionWatchdogService>();
builder.Services.AddHostedService<InputHotPlugService>();
builder.Services.AddHostedService(sp => new NamedPipeIpcServer(
    sp.GetRequiredService<EngineCommandDispatcher>(),
    sp.GetRequiredService<AuditLogger>(),
    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NamedPipeIpcServer>>(),
    allowCurrentUserDevMode: consoleMode,
    pipeName: IpcProtocol.PipeName));

using IHost host = builder.Build();
try
{
    await host.RunAsync();
}
finally
{
    isolationEngine.RecordCleanShutdown();
}
