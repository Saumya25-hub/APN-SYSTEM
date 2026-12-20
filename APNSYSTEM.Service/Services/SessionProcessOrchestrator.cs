using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using APNSYSTEM.Engine.Ipc;
using APNSYSTEM.Engine.Models;

namespace APNSYSTEM.Service.Services;

/// <summary>
/// Phase E2 — Official Windows NT Session 0 -> Interactive Session process orchestrator & watchdog.
/// Uses WTSAPI32 (WTSEnumerateSessionsW, WTSQueryUserToken), USERENV (CreateEnvironmentBlock),
/// and ADVAPI32 (CreateProcessAsUserW) with guaranteed handle cleanup.
/// Never bypasses Session 0 isolation or modifies OS tokens/policies illegally.
/// </summary>
public sealed class SessionProcessOrchestrator : IDisposable
{
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNewConsole = 0x00000010;
    private const uint NormalPriorityClass = 0x00000020;

    private const int WtsUserName = 5;
    private const int WtsDomainName = 7;

    private const int MaxConsecutiveFailures = 5;
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60)
    ];

    private sealed class SeatAgentEntry
    {
        public required int SeatNumber { get; init; }
        public required int SessionId { get; set; }
        public required string ExecutablePath { get; set; }
        public string? Arguments { get; set; }
        public bool AutoRestart { get; set; } = true;

        public string State { get; set; } = "Registered";
        public int? ProcessId { get; set; }
        public int RestartCount { get; set; }
        public int ConsecutiveFailures { get; set; }
        public DateTimeOffset? LastStartedAt { get; set; }
        public DateTimeOffset? NextRetryAt { get; set; }
        public string? LastError { get; set; }
    }

    private readonly AuditLogger _auditLogger;
    private readonly ConcurrentDictionary<int, SeatAgentEntry> _agents = new();
    private readonly ConcurrentDictionary<int, string> _lastSessionStates = new();
    private readonly object _tickLock = new();

    public SessionProcessOrchestrator(AuditLogger auditLogger)
    {
        _auditLogger = auditLogger;
    }

    public IReadOnlyList<SessionSnapshot> EnumerateSessions()
    {
        var results = new List<SessionSnapshot>();
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out IntPtr pInfo, out int count) || pInfo == IntPtr.Zero)
        {
            return results;
        }

        try
        {
            int structSize = Marshal.SizeOf<WtsSessionInfo>();
            for (int i = 0; i < count; i++)
            {
                IntPtr current = IntPtr.Add(pInfo, i * structSize);
                WtsSessionInfo info = Marshal.PtrToStructure<WtsSessionInfo>(current);
                string state = MapWtsState(info.State);
                string user = QueryWtsString(info.SessionId, WtsUserName);
                string domain = QueryWtsString(info.SessionId, WtsDomainName);
                results.Add(new SessionSnapshot(info.SessionId, info.pWinStationName ?? string.Empty, state, user, domain));
            }
        }
        finally
        {
            WTSFreeMemory(pInfo);
        }

        return results;
    }

    public IReadOnlyList<SeatAgentStatusDto> ListSeatAgents()
    {
        return _agents.Values
            .OrderBy(a => a.SeatNumber)
            .Select(a => new SeatAgentStatusDto(
                a.SeatNumber,
                a.SessionId,
                a.ExecutablePath,
                a.State,
                a.ProcessId,
                a.RestartCount,
                a.ConsecutiveFailures,
                a.LastStartedAt,
                a.LastError))
            .ToList();
    }

    public LaunchResultDto RegisterAndStartSeatAgent(RegisterSeatAgentRequest request, string caller)
    {
        if (request.SeatNumber <= 0)
        {
            return new LaunchResultDto(false, null, 87, "SeatNumber must be >= 1.");
        }

        if (request.SessionId <= 0)
        {
            return new LaunchResultDto(false, null, 87, "SessionId must be > 0 (Session 0 is strictly non-interactive).");
        }

        if (string.IsNullOrWhiteSpace(request.ExecutablePath) || !Path.IsPathRooted(request.ExecutablePath))
        {
            return new LaunchResultDto(false, null, 87, "ExecutablePath must be a rooted absolute path.");
        }

        if (!File.Exists(request.ExecutablePath))
        {
            return new LaunchResultDto(false, null, 2, $"Executable not found: {request.ExecutablePath}");
        }

        // Stop any existing agent bound to this seat before replacing
        if (_agents.TryGetValue(request.SeatNumber, out SeatAgentEntry? existing))
        {
            TerminateProcessSafe(existing.ProcessId);
        }

        var entry = new SeatAgentEntry
        {
            SeatNumber = request.SeatNumber,
            SessionId = request.SessionId,
            ExecutablePath = request.ExecutablePath,
            Arguments = request.Arguments,
            AutoRestart = request.AutoRestart,
            State = "Registered"
        };

        _agents[request.SeatNumber] = entry;
        _auditLogger.Write("INFO", "AGENT_REGISTERED", caller, $"seat={entry.SeatNumber} session={entry.SessionId} exe=\"{entry.ExecutablePath}\"");

        LaunchResultDto launch = TryLaunchEntry(entry);
        return launch;
    }

    public bool StopSeatAgent(int seatNumber, string caller)
    {
        if (!_agents.TryRemove(seatNumber, out SeatAgentEntry? entry))
        {
            return false;
        }

        TerminateProcessSafe(entry.ProcessId);
        _auditLogger.Write("INFO", "AGENT_STOPPED", caller, $"seat={seatNumber} pid={entry.ProcessId}");
        return true;
    }

    public void StopAll()
    {
        foreach (int seatNumber in _agents.Keys.ToList())
        {
            StopSeatAgent(seatNumber, "SYSTEM_SHUTDOWN");
        }
    }

    /// <summary>
    /// Called periodically by SessionWatchdogService to monitor session transitions & crashed seat agents.
    /// </summary>
    public void WatchdogTick()
    {
        lock (_tickLock)
        {
            IReadOnlyList<SessionSnapshot> sessions = EnumerateSessions();
            var sessionMap = sessions.ToDictionary(s => s.SessionId);

            // Detect session state transitions
            foreach (SessionSnapshot s in sessions)
            {
                if (_lastSessionStates.TryGetValue(s.SessionId, out string? prevState))
                {
                    if (!string.Equals(prevState, s.State, StringComparison.Ordinal))
                    {
                        _auditLogger.Write("INFO", "SESSION_STATE_CHANGED", "SYSTEM", $"session={s.SessionId} user=\"{s.UserName}\" {prevState} -> {s.State}");
                        _lastSessionStates[s.SessionId] = s.State;
                    }
                }
                else
                {
                    _lastSessionStates[s.SessionId] = s.State;
                }
            }

            foreach (int trackedId in _lastSessionStates.Keys.ToList())
            {
                if (!sessionMap.ContainsKey(trackedId))
                {
                    _lastSessionStates.TryRemove(trackedId, out _);
                    _auditLogger.Write("INFO", "SESSION_REMOVED", "SYSTEM", $"session={trackedId}");
                }
            }

            // Evaluate every registered seat agent
            DateTimeOffset now = DateTimeOffset.Now;
            foreach (SeatAgentEntry entry in _agents.Values)
            {
                if (entry.State == "Faulted" || entry.State == "Stopped")
                {
                    continue;
                }

                if (!sessionMap.TryGetValue(entry.SessionId, out SessionSnapshot? sess) ||
                    (sess.State != "Active" && sess.State != "Connected"))
                {
                    if (entry.State != "WaitingForSession")
                    {
                        entry.State = "WaitingForSession";
                        entry.LastError = $"Target session {entry.SessionId} is not Active/Connected.";
                        _auditLogger.Write("WARN", "AGENT_WAITING_SESSION", "SYSTEM", $"seat={entry.SeatNumber} session={entry.SessionId}");
                    }
                    continue;
                }

                if (entry.ProcessId is int pid && IsProcessAlive(pid))
                {
                    // Healthy — reset consecutive failure counter once running stably > 30s
                    if (entry.LastStartedAt.HasValue && (now - entry.LastStartedAt.Value) > TimeSpan.FromSeconds(30))
                    {
                        entry.ConsecutiveFailures = 0;
                    }
                    entry.State = "Running";
                    continue;
                }

                if (entry.State == "WaitingForPrivilege")
                {
                    // Do not spin-loop retry when service lacks SeTcbPrivilege (e.g., non-admin dev mode)
                    continue;
                }

                // Process exited or never started
                if (entry.ProcessId.HasValue)
                {
                    _auditLogger.Write("WARN", "AGENT_CRASHED", "SYSTEM", $"seat={entry.SeatNumber} prevPid={entry.ProcessId}");
                    entry.ProcessId = null;
                    entry.ConsecutiveFailures++;
                }

                if (!entry.AutoRestart)
                {
                    entry.State = "Stopped";
                    continue;
                }

                if (entry.ConsecutiveFailures >= MaxConsecutiveFailures)
                {
                    entry.State = "Faulted";
                    entry.LastError = $"Exceeded max consecutive crashes ({MaxConsecutiveFailures}). Auto-restart halted.";
                    _auditLogger.Write("ERROR", "AGENT_FAULTED", "SYSTEM", $"seat={entry.SeatNumber} crashes={entry.ConsecutiveFailures}");
                    continue;
                }

                if (entry.NextRetryAt.HasValue && now < entry.NextRetryAt.Value)
                {
                    continue;
                }

                entry.RestartCount++;
                LaunchResultDto retryResult = TryLaunchEntry(entry);
                if (!retryResult.Launched)
                {
                    int idx = Math.Clamp(entry.ConsecutiveFailures, 0, BackoffSchedule.Length - 1);
                    entry.NextRetryAt = now + BackoffSchedule[idx];
                }
                else
                {
                    entry.NextRetryAt = null;
                    _auditLogger.Write("INFO", "AGENT_RESTARTED", "SYSTEM", $"seat={entry.SeatNumber} pid={retryResult.ProcessId} restartCount={entry.RestartCount}");
                }
            }
        }
    }

    /// <summary>
    /// Official Microsoft pattern: WTSQueryUserToken -> CreateEnvironmentBlock -> CreateProcessAsUserW
    /// targeting "winsta0\default". Closes EVERY native handle in finally blocks to prevent leaks.
    /// </summary>
    public LaunchResultDto LaunchProcessInSession(int sessionId, string executablePath, string? arguments)
    {
        if (!WTSQueryUserToken(sessionId, out IntPtr hUserToken) || hUserToken == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            string reason = err switch
            {
                1314 => "ERROR_PRIVILEGE_NOT_HELD (SeTcbPrivilege required — must run as LocalSystem Windows Service in Session 0).",
                5 => "ERROR_ACCESS_DENIED (Administrator / LocalSystem context required).",
                1008 => "ERROR_NO_TOKEN (No interactive user is currently logged into this session).",
                _ => $"WTSQueryUserToken failed with Win32 error {err}."
            };
            return new LaunchResultDto(false, null, err, reason);
        }

        IntPtr pEnv = IntPtr.Zero;
        var pi = new ProcessInformation();
        try
        {
            CreateEnvironmentBlock(out pEnv, hUserToken, false);

            var si = new StartupInfo
            {
                cb = Marshal.SizeOf<StartupInfo>(),
                lpDesktop = @"winsta0\default"
            };

            string cmdLine = string.IsNullOrWhiteSpace(arguments)
                ? $"\"{executablePath}\""
                : $"\"{executablePath}\" {arguments}";

            string? workingDir = Path.GetDirectoryName(executablePath);
            uint creationFlags = NormalPriorityClass | CreateNewConsole | (pEnv != IntPtr.Zero ? CreateUnicodeEnvironment : 0);

            bool ok = CreateProcessAsUserW(
                hUserToken,
                executablePath,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                bInheritHandles: false,
                creationFlags,
                pEnv,
                workingDir,
                ref si,
                out pi);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                return new LaunchResultDto(false, null, err, $"CreateProcessAsUserW failed with Win32 error {err}.");
            }

            return new LaunchResultDto(true, pi.dwProcessId, 0, $"Launched PID {pi.dwProcessId} into Session {sessionId}.");
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            if (pEnv != IntPtr.Zero) DestroyEnvironmentBlock(pEnv);
            CloseHandle(hUserToken);
        }
    }

    private LaunchResultDto TryLaunchEntry(SeatAgentEntry entry)
    {
        LaunchResultDto result = LaunchProcessInSession(entry.SessionId, entry.ExecutablePath, entry.Arguments);
        if (result.Launched)
        {
            entry.ProcessId = result.ProcessId;
            entry.State = "Running";
            entry.LastStartedAt = DateTimeOffset.Now;
            entry.LastError = null;
            _auditLogger.Write("INFO", "AGENT_LAUNCHED", "SYSTEM", $"seat={entry.SeatNumber} session={entry.SessionId} pid={result.ProcessId}");
        }
        else
        {
            entry.ProcessId = null;
            entry.LastError = result.Message;
            entry.State = result.Win32Error is 1314 or 5 ? "WaitingForPrivilege" : "WaitingForSession";
            _auditLogger.Write("WARN", "AGENT_LAUNCH_FAILED", "SYSTEM", $"seat={entry.SeatNumber} err={result.Win32Error} msg=\"{result.Message}\"");
        }

        return result;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void TerminateProcessSafe(int? pid)
    {
        if (pid is null or <= 0) return;
        try
        {
            using var p = Process.GetProcessById(pid.Value);
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
            }
        }
        catch
        {
            // Process may already have exited
        }
    }

    private static string MapWtsState(int state) => state switch
    {
        0 => "Active",
        1 => "Connected",
        2 => "ConnectQuery",
        3 => "Shadow",
        4 => "Disconnected",
        5 => "Idle",
        6 => "Listen",
        7 => "Reset",
        8 => "Down",
        9 => "Init",
        _ => $"State({state})"
    };

    private static string QueryWtsString(int sessionId, int infoClass)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, infoClass, out IntPtr buffer, out _))
        {
            return string.Empty;
        }

        try
        {
            return buffer != IntPtr.Zero ? (Marshal.PtrToStringUni(buffer) ?? string.Empty) : string.Empty;
        }
        finally
        {
            if (buffer != IntPtr.Zero) WTSFreeMemory(buffer);
        }
    }

    public void Dispose()
    {
        StopAll();
    }

    // --- Native Win32 P/Invoke ---
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr hServer, int reserved, int version, out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr hServer, int sessionId, int wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(int sessionId, out IntPtr phToken);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUserW(
        IntPtr hToken,
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WtsSessionInfo
    {
        public int SessionId;
        public string? pWinStationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }
}
