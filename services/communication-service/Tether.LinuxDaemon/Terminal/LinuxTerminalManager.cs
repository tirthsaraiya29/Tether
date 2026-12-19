using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Common;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Terminal;

public sealed class TerminalSessionInfo
{
    public string Id { get; init; } = "";
    public string SessionId => Id;
    public string ShellType { get; init; } = "";
    public string WorkingDir { get; init; } = "";
    public bool IsAlive { get; init; } = true;
    public string OwnerDeviceId { get; init; } = "";
}

public sealed class LinuxTerminalManager : IDisposable
{
    private sealed class TerminalSession : IDisposable
    {
        public string Id { get; }
        public string ShellType { get; }
        public string CurrentDirectory { get; set; }
        public Process Process { get; }
        public StreamWriter Stdin { get; }
        public List<string> HistoryBuffer { get; } = new(500);
        public object Lock { get; } = new();
        public string OwnerDeviceId { get; }
        public bool UsesPty { get; }
        public int Columns { get; set; } = 80;
        public int Rows { get; set; } = 24;
        private int _historyChars;

        public TerminalSession(string id, string shellType, string currentDirectory, Process process, StreamWriter stdin, string ownerDeviceId, bool usesPty)
        {
            Id = id;
            ShellType = shellType;
            CurrentDirectory = currentDirectory;
            Process = process;
            Stdin = stdin;
            OwnerDeviceId = ownerDeviceId;
            UsesPty = usesPty;
        }

        public void AppendHistory(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (Lock)
            {
                if (text.Length > 65536) text = text[^65536..];
                HistoryBuffer.Add(text);
                _historyChars += text.Length;
                while (_historyChars > 65536 && HistoryBuffer.Count > 1)
                {
                    _historyChars -= HistoryBuffer[0].Length;
                    HistoryBuffer.RemoveAt(0);
                }
            }
        }

        public void Dispose()
        {
            try { Stdin.Dispose(); } catch { }
            try
            {
                if (!Process.HasExited)
                {
                    Process.Kill(true);
                }
                Process.Dispose();
            }
            catch { }
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();

    [DllImport("libc", EntryPoint = "getpwuid")]
    private static extern IntPtr getpwuid(uint uid);

    [DllImport("libc", EntryPoint = "getpwnam")]
    private static extern IntPtr getpwnam(string name);

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    private static readonly string[] RestrictedAdminPatterns =
    {
        "sudo ", "sudo\t", "sudo\n", "sudo\r",
        "su ", "su\t", "su\n", "su\r",
        "pkexec", "doas", "passwd "
    };

    private const int MaxActiveSessions = 8;
    private const int MaxSessionsPerDevice = 4;
    private readonly object _sessionLock = new();
    public Action<string, string>? OnSessionExited { get; set; }
    private readonly ConcurrentDictionary<string, TerminalSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ITetherLogger _logger;
    private volatile bool _disposed;

    // Callback: (sessionId, outputChunk, currentDir, ownerDeviceId)
    public Action<string, string, string, string>? OnOutputReceived { get; set; }

    // Callback: (sessionId, ownerDeviceId)
    public LinuxTerminalManager(ITetherLogger logger)
    {
        _logger = logger;
    }

    public TerminalSessionInfo StartSession(string shellType, string? initialDir = null, string? customId = null, string? ownerDeviceId = null)
    {
        if (string.IsNullOrWhiteSpace(ownerDeviceId))
        {
            throw new ArgumentException("Terminal session owner device ID is mandatory.", nameof(ownerDeviceId));
        }

        lock (_sessionLock)
        {
            string effectiveOwner = ownerDeviceId.Trim();

            // Evict exited processes
            foreach (var kvp in _sessions)
            {
                if (kvp.Value.Process.HasExited)
                {
                    if (_sessions.TryRemove(kvp.Key, out var dead)) dead.Dispose();
                }
            }

            if (_sessions.Count >= MaxActiveSessions)
            {
                throw new InvalidOperationException($"Maximum terminal session capacity ({MaxActiveSessions}) reached.");
            }
            int ownerCount = _sessions.Values.Count(s =>
                string.Equals(s.OwnerDeviceId, effectiveOwner, StringComparison.OrdinalIgnoreCase));
            if (ownerCount >= MaxSessionsPerDevice)
            {
                throw new InvalidOperationException($"Maximum terminal session quota ({MaxSessionsPerDevice}) reached for this device.");
            }

            string id;
            if (!string.IsNullOrEmpty(customId) && Regex.IsMatch(customId, @"^[a-zA-Z0-9_\-]{1,32}$"))
            {
                if (_sessions.TryGetValue(customId, out var existing))
                {
                    if (!string.Equals(existing.OwnerDeviceId, effectiveOwner, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new UnauthorizedAccessException($"Terminal session '{customId}' is owned by another device.");
                    }

                    if (!existing.Process.HasExited)
                    {
                        string history;
                        lock (existing.Lock)
                        {
                            history = string.Join("", existing.HistoryBuffer);
                        }
                        if (!string.IsNullOrEmpty(history))
                        {
                            OnOutputReceived?.Invoke(existing.Id, history, existing.CurrentDirectory, existing.OwnerDeviceId);
                        }

                        return new TerminalSessionInfo
                        {
                            Id = existing.Id,
                            ShellType = existing.ShellType,
                            WorkingDir = existing.CurrentDirectory,
                            OwnerDeviceId = existing.OwnerDeviceId,
                            IsAlive = true
                        };
                    }

                    _sessions.TryRemove(customId, out _);
                    existing.Dispose();
                }
                id = customId;
            }
            else
            {
                byte[] randomBytes = new byte[16];
                RandomNumberGenerator.Fill(randomBytes);
                id = Convert.ToHexString(randomBytes).ToLowerInvariant();
            }

            var sessionInfo = PlatformDetection.GetActiveSessionInfo();
            string? targetUser = GetInteractiveNonRootUser(sessionInfo);
            string? passwdHome = GetUserHomeDirectory(targetUser);
            string userHome = !string.IsNullOrEmpty(passwdHome)
                ? passwdHome
                : (!string.IsNullOrEmpty(targetUser)
                    ? $"/home/{targetUser}"
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

            bool isRoot = OperatingSystem.IsLinux() && geteuid() == 0;
            string workingDir = IsSafeWorkingDirectory(initialDir, userHome, isRoot)
                ? initialDir!
                : (Directory.Exists(userHome) ? userHome : (OperatingSystem.IsWindows() ? Environment.CurrentDirectory : "/"));

            string selectedShell = ResolveShell(shellType, GetUserLoginShell(targetUser));
            string? scriptPath = OperatingSystem.IsLinux() && File.Exists("/usr/bin/script") ? "/usr/bin/script" : null;
            bool usePty = scriptPath != null;

            ProcessStartInfo psi;
            if (isRoot)
            {
                if (string.IsNullOrEmpty(targetUser) || targetUser == "root")
                {
                    _logger.Error("LinuxTerminalManager: Remote terminal refused because no non-root user session exists. Accidental root execution is blocked.");
                    throw new UnauthorizedAccessException("Remote terminal refused: no active non-root user session found. Spawning terminal as root is strictly blocked.");
                }

                string runuserPath = File.Exists("/usr/sbin/runuser") ? "/usr/sbin/runuser"
                    : (File.Exists("/sbin/runuser") ? "/sbin/runuser" : "runuser");

                // Drop privileges to active session user via runuser with safe ArgumentList.
                // `script` allocates a real pseudoterminal so TUI applications and SIGINT work.
                psi = new ProcessStartInfo
                {
                    FileName = runuserPath,
                    WorkingDirectory = workingDir,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-p");
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add(targetUser);
                psi.ArgumentList.Add("--");
                if (usePty)
                {
                    psi.ArgumentList.Add(scriptPath!);
                    psi.ArgumentList.Add("-q");
                    psi.ArgumentList.Add("-f");
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add(selectedShell);
                    psi.ArgumentList.Add("/dev/null");
                }
                else
                {
                    psi.ArgumentList.Add(selectedShell);
                }
            }
            else
            {
                psi = new ProcessStartInfo
                {
                    FileName = usePty ? scriptPath! : selectedShell,
                    WorkingDirectory = workingDir,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                if (usePty)
                {
                    psi.ArgumentList.Add("-q");
                    psi.ArgumentList.Add("-f");
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add(selectedShell);
                    psi.ArgumentList.Add("/dev/null");
                }
            }

            ApplyAllowlistedEnvironment(psi, sessionInfo, userHome, selectedShell, targetUser);
            psi.Environment["TERM"] = "xterm-256color";
            psi.Environment["COLORTERM"] = "truecolor";

            Process proc;
            try
            {
                proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to spawn shell process '{selectedShell}'.");
            }
            catch (Exception ex)
            {
                _logger.Error($"LinuxTerminalManager: Spawn exception: {ex.Message}");
                throw;
            }

            var stdinWriter = proc.StandardInput;
            var session = new TerminalSession(id, selectedShell, workingDir, proc, stdinWriter, effectiveOwner, usePty);
            _sessions[id] = session;

            proc.EnableRaisingEvents = true;
            proc.Exited += (s, e) =>
            {
                // Release the process and stdin handles when the shell dies on its own.
                TerminalSession? dead = null;
                lock (_sessionLock)
                {
                    _sessions.TryRemove(id, out dead);
                }
                dead?.Dispose();
                if (dead != null) OnSessionExited?.Invoke(id, effectiveOwner);
            };

            Task.Run(() => ReadStreamLoop(proc.StandardOutput, id, session));
            Task.Run(() => ReadStreamLoop(proc.StandardError, id, session));

            string intro = $"Tether Linux Remote Terminal [{selectedShell}]\r\nWorking Directory: {workingDir}\r\nSession ID: {id}\r\n\r\n";
            session.AppendHistory(intro);
            OnOutputReceived?.Invoke(id, intro, workingDir, effectiveOwner);

            return new TerminalSessionInfo
            {
                Id = id,
                ShellType = selectedShell,
                WorkingDir = workingDir,
                OwnerDeviceId = effectiveOwner,
                IsAlive = true
            };
        }
    }

    public bool SendInput(string sessionId, string input, string? ownerDeviceId = null)
    {
        if (string.IsNullOrWhiteSpace(ownerDeviceId) || string.IsNullOrEmpty(sessionId) || input == null || input.Contains('\0') || input.Length > 32768)
        {
            return false;
        }

        if (!_sessions.TryGetValue(sessionId, out var session) || session.Process.HasExited)
        {
            return false;
        }

        if (!string.Equals(session.OwnerDeviceId, ownerDeviceId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            _logger.Warning($"LinuxTerminalManager: Cross-device terminal access rejected for session {sessionId}.");
            return false;
        }

        // In a real PTY, writing ETX invokes the line discipline and delivers SIGINT to the
        // foreground process group without killing the shell itself. For the pipe fallback,
        // signal the process directly.
        if (input == "\u0003" && OperatingSystem.IsLinux() && !session.UsesPty)
        {
            try
            {
                return kill(session.Process.Id, 2 /* SIGINT */) == 0;
            }
            catch
            {
                return false;
            }
        }

        string lower = input.ToLowerInvariant();
        foreach (var pattern in RestrictedAdminPatterns)
        {
            if (lower.Contains(pattern))
            {
                string alert = $"\r\n[Security Notice] Command blocked: administrative elevation ({pattern.Trim()}) is restricted in remote terminal.\r\n";
                session.AppendHistory(alert);
                OnOutputReceived?.Invoke(session.Id, alert, session.CurrentDirectory, session.OwnerDeviceId);
                return false;
            }
        }

        try
        {
            // Normalize CRLF to LF for POSIX shells so trailing '\r' is not interpreted as part of the command token
            string effectiveInput = OperatingSystem.IsLinux() ? input.Replace("\r\n", "\n") : input;

            lock (session.Lock)
            {
                session.Stdin.Write(effectiveInput);
                session.Stdin.Flush();
            }
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxTerminalManager: SendInput failed: {ex.Message}");
            return false;
        }
    }

    public bool CloseSession(string sessionId, string? ownerDeviceId = null)
    {
        if (string.IsNullOrWhiteSpace(ownerDeviceId) || string.IsNullOrEmpty(sessionId)) return false;

        if (_sessions.TryGetValue(sessionId, out var session))
        {
            if (!string.Equals(session.OwnerDeviceId, ownerDeviceId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (_sessions.TryRemove(sessionId, out var removed))
            {
                removed.Dispose();
                return true;
            }
        }

        return false;
    }

    public bool ResizeSession(string sessionId, int columns, int rows, string? ownerDeviceId = null)
    {
        if (string.IsNullOrWhiteSpace(ownerDeviceId) || string.IsNullOrEmpty(sessionId) ||
            columns < 1 || columns > 500 || rows < 1 || rows > 300)
            return false;
        if (!_sessions.TryGetValue(sessionId, out var session) || session.Process.HasExited)
            return false;
        if (!string.Equals(session.OwnerDeviceId, ownerDeviceId.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        lock (session.Lock)
        {
            session.Columns = columns;
            session.Rows = rows;
        }
        return true;
    }

    public int CloseDeviceSessions(string ownerDeviceId)
    {
        if (string.IsNullOrWhiteSpace(ownerDeviceId)) return 0;
        string effectiveOwner = ownerDeviceId.Trim();
        int closedCount = 0;

        lock (_sessionLock)
        {
            foreach (var kvp in _sessions)
            {
                if (string.Equals(kvp.Value.OwnerDeviceId, effectiveOwner, StringComparison.OrdinalIgnoreCase) &&
                    _sessions.TryRemove(kvp.Key, out var session))
                {
                    session.Dispose();
                    closedCount++;
                }
            }
        }

        if (closedCount > 0)
            _logger.Info($"LinuxTerminalManager: Closed {closedCount} terminal session(s) for device '{effectiveOwner}'.");
        return closedCount;
    }

    public List<string> GetHistory(string sessionId, string? ownerDeviceId = null)
    {
        if (string.IsNullOrWhiteSpace(ownerDeviceId) || string.IsNullOrEmpty(sessionId)) return new();

        if (_sessions.TryGetValue(sessionId, out var session))
        {
            if (!string.Equals(session.OwnerDeviceId, ownerDeviceId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new();
            }

            lock (session.Lock)
            {
                return new List<string>(session.HistoryBuffer);
            }
        }

        return new();
    }

    public List<TerminalSessionInfo> ListSessions(string? ownerDeviceId = null)
    {
        if (string.IsNullOrWhiteSpace(ownerDeviceId)) return new();
        string effectiveOwner = ownerDeviceId.Trim();

        List<TerminalSession> snapshot;
        lock (_sessionLock)
        {
            snapshot = _sessions.Values.ToList();
        }
        var result = new List<TerminalSessionInfo>();
        foreach (var s in snapshot)
        {
            if (!string.Equals(s.OwnerDeviceId, effectiveOwner, StringComparison.OrdinalIgnoreCase)) continue;
            bool alive;
            try { alive = !s.Process.HasExited; } catch { alive = false; }
            result.Add(new TerminalSessionInfo
            {
                Id = s.Id,
                ShellType = s.ShellType,
                WorkingDir = s.CurrentDirectory,
                IsAlive = alive,
                OwnerDeviceId = s.OwnerDeviceId
            });
        }
        return result;
    }

    private async Task ReadStreamLoop(StreamReader reader, string sessionId, TerminalSession session)
    {
        var buffer = new char[4096];
        try
        {
            while (!_disposed)
            {
                int read = await reader.ReadAsync(buffer, 0, buffer.Length);
                if (read <= 0) break;

                string text = new string(buffer, 0, read);
                session.AppendHistory(text);

                // Check directory change prompts (e.g. user@host:path$ or /path $)
                var match = Regex.Match(text, @"[:\s](/[a-zA-Z0-9_\-\./]+)\s*[\$#>]");
                if (match.Success)
                {
                    string parsedDir = match.Groups[1].Value.Trim();
                    if (Directory.Exists(parsedDir))
                    {
                        session.CurrentDirectory = parsedDir;
                    }
                }

                OnOutputReceived?.Invoke(sessionId, text, session.CurrentDirectory, session.OwnerDeviceId);
            }
        }
        catch { }
    }

    private static string? GetInteractiveNonRootUser(LinuxSessionInfo sessionInfo)
    {
        if (PlatformDetection.IsRoot)
        {
            // A privileged daemon must only act on an explicitly identified active non-root session.
            if (!string.IsNullOrEmpty(sessionInfo.UserName) && sessionInfo.UserName != "root" &&
                PlatformDetection.IsSafeNonRootDesktopSession(sessionInfo))
            {
                return sessionInfo.UserName;
            }
            return null;
        }

        if (!string.IsNullOrEmpty(sessionInfo.UserName) && sessionInfo.UserName != "root")
            return sessionInfo.UserName;

        return !string.IsNullOrEmpty(Environment.UserName) && Environment.UserName != "root"
            ? Environment.UserName
            : null;
    }

    private static readonly HashSet<string> AllowedShellNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "zsh", "sh", "fish", "pwsh", "dash", "ksh"
    };

    /// <summary>Login shell for the interactive user; null when unknown.</summary>
    public static string? GetUserLoginShell(string? user)
    {
        if (string.IsNullOrEmpty(user) || !OperatingSystem.IsLinux()) return null;
        try
        {
            lock (PlatformDetection.NssLock)
            {
                IntPtr ptr = getpwnam(user);
                if (ptr != IntPtr.Zero)
                {
                    IntPtr shellPtr = Marshal.ReadIntPtr(ptr, 5 * IntPtr.Size);
                    if (shellPtr != IntPtr.Zero)
                    {
                        string? shell = Marshal.PtrToStringUTF8(shellPtr)?.Trim();
                        if (!string.IsNullOrEmpty(shell) && shell.StartsWith('/') && !shell.Contains(' ') && File.Exists(shell))
                        {
                            return AllowedShellNames.Contains(Path.GetFileName(shell)) ? shell : null;
                        }
                    }
                }
            }
        }
        catch { }
        return null;
    }

    public static string? GetUserHomeDirectory(string? user)
    {
        if (string.IsNullOrEmpty(user) || !OperatingSystem.IsLinux()) return null;
        return PlatformDetection.GetUserHomeDirectory(user);
    }

    private static string? ExistingShell(string name)
    {
        foreach (var dir in new[] { "/usr/bin/", "/bin/", "/usr/local/bin/" })
        {
            string path = dir + name;
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static bool IsSafeWorkingDirectory(string? initialDir, string userHome, bool isRoot)
    {
        if (string.IsNullOrWhiteSpace(initialDir) || initialDir.Contains("..", StringComparison.Ordinal))
            return false;
        try
        {
            var info = new DirectoryInfo(initialDir);
            if (!info.Exists || info.LinkTarget != null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
            if (!isRoot) return true;
            string full = info.FullName.TrimEnd(Path.DirectorySeparatorChar);
            string homeFull = Path.GetFullPath(userHome).TrimEnd(Path.DirectorySeparatorChar);
            return full.Equals(homeFull, StringComparison.Ordinal) ||
                   full.StartsWith(homeFull + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static void ApplyAllowlistedEnvironment(
        ProcessStartInfo psi,
        LinuxSessionInfo session,
        string userHome,
        string selectedShell,
        string? targetUser)
    {
        psi.Environment.Clear();
        psi.Environment["PATH"] = "/usr/local/bin:/usr/bin:/bin";
        psi.Environment["LANG"] = "C.UTF-8";
        psi.Environment["HOME"] = userHome;
        psi.Environment["SHELL"] = selectedShell;
        if (!string.IsNullOrEmpty(targetUser))
        {
            psi.Environment["USER"] = targetUser;
            psi.Environment["LOGNAME"] = targetUser;
        }
        if (!string.IsNullOrEmpty(session.XdgRuntimeDir) && session.XdgRuntimeDir.StartsWith('/') &&
            !session.XdgRuntimeDir.Contains("..", StringComparison.Ordinal) &&
            Directory.Exists(session.XdgRuntimeDir))
        {
            psi.Environment["XDG_RUNTIME_DIR"] = session.XdgRuntimeDir;
            psi.Environment["DBUS_SESSION_BUS_ADDRESS"] = $"unix:path={session.XdgRuntimeDir}/bus";
        }
        if (!string.IsNullOrEmpty(session.DisplayName) && !session.DisplayName.Contains('\0'))
            psi.Environment["DISPLAY"] = session.DisplayName;
        if (!string.IsNullOrEmpty(session.WaylandDisplay) && !session.WaylandDisplay.Contains('\0'))
            psi.Environment["WAYLAND_DISPLAY"] = session.WaylandDisplay;
        if (!string.IsNullOrEmpty(session.XAuthority) && session.XAuthority.StartsWith('/') &&
            !session.XAuthority.Contains("..", StringComparison.Ordinal))
            psi.Environment["XAUTHORITY"] = session.XAuthority;
    }

    public static string ResolveShell(string requested, string? loginShell = null)
    {
        string reqLower = (requested ?? "").Trim().ToLowerInvariant();

        if (OperatingSystem.IsWindows())
        {
            return Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
        }

        bool useLogin = reqLower.Length == 0 || reqLower == "default" || reqLower == "login";
        if (useLogin && loginShell != null) return loginShell;

        if (reqLower == "pwsh" || reqLower == "powershell" || reqLower == "powershell7")
        {
            return ExistingShell("pwsh") ?? loginShell ?? ExistingShell("bash") ?? ExistingShell("sh") ?? "/bin/sh";
        }

        if (AllowedShellNames.Contains(reqLower))
        {
            return ExistingShell(reqLower) ?? loginShell ?? ExistingShell("bash") ?? ExistingShell("sh") ?? "/bin/sh";
        }

        // Unknown request: never execute it; fall back to the user's own shell.
        return loginShell ?? ExistingShell("bash") ?? ExistingShell("sh") ?? "/bin/sh";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        List<TerminalSession> sessions;
        lock (_sessionLock)
        {
            sessions = _sessions.Values.ToList();
            _sessions.Clear();
        }
        foreach (var s in sessions)
        {
            try { s.Dispose(); } catch { }
        }
    }
}
