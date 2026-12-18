using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Tether.Shared.Security;

/// <summary>
/// Thread-safe, cross-process-safe, persistent pairing attempt-control store.
/// Enforces per-source, per-device-identity, and global abuse-control budgets with escalating
/// cooldowns. Fails closed if persisted state is corrupt or cannot be persisted.
/// </summary>
public sealed class PairingThrottleStore
{
    public const int MaxFailuresPerSource = 10;
    public const int MaxFailuresPerDevice = 10;
    public const int MaxFailuresGlobal = 40;
    public const int MaxTrackedSources = 1024;
    public static readonly TimeSpan SourceFailureWindow = TimeSpan.FromMinutes(10);
    private const int MaxStateFileBytes = 512 * 1024;
    private const int O_RDWR = 0x2;
    private const int O_CREAT = 0x40;
    private const int O_NOFOLLOW = 0x20000;
    private const int O_CLOEXEC = 0x80000;
    private const int LOCK_EX = 2;
    private const int LOCK_NB = 4;
    private const int EINTR = 4;
    private const int EAGAIN = 11;
    private const uint PrivateFileMode = 0x180; // 0600 octal

    [DllImport("libc", SetLastError = true, EntryPoint = "open")]
    private static extern int LinuxOpen(string pathname, int flags, uint mode);

    [DllImport("libc", SetLastError = true, EntryPoint = "flock")]
    private static extern int LinuxFlock(int fd, int operation);

    [DllImport("libc", SetLastError = true, EntryPoint = "close")]
    private static extern int LinuxClose(int fd);

    [DllImport("libc", SetLastError = true, EntryPoint = "fchmod")]
    private static extern int LinuxFchmod(int fd, uint mode);

    private sealed record PersistedEntry(int Count, long WindowStartTicksUtc, long LockedUntilTicksUtc);

    private sealed record PersistedEnvelope(
        int Version,
        int GlobalCount,
        long GlobalWindowStartTicksUtc,
        long GlobalLockedUntilTicksUtc,
        Dictionary<string, PersistedEntry> Entries,
        string? IntegritySha256Hex = null);

    private readonly string? _stateFilePath;
    private readonly int _maxFailuresGlobal;
    private readonly object _gate = new();
    private readonly Dictionary<string, (int Count, DateTimeOffset WindowStart, DateTimeOffset LockedUntil)> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    private int _globalCount;
    private DateTimeOffset _globalWindowStart = DateTimeOffset.MinValue;
    private DateTimeOffset _globalLockedUntil = DateTimeOffset.MinValue;
    private bool _stateCorrupted;
    private bool _persistenceFailed;
    private byte[]? _integrityKey;

    public bool IsInSafeFailureState
    {
        get { lock (_gate) return _stateCorrupted || _persistenceFailed; }
    }

    public PairingThrottleStore(string? stateFilePath = null, int maxFailuresGlobal = MaxFailuresGlobal)
    {
        _stateFilePath = stateFilePath;
        _maxFailuresGlobal = maxFailuresGlobal > 0 ? maxFailuresGlobal : MaxFailuresGlobal;
        if (!string.IsNullOrWhiteSpace(_stateFilePath))
        {
            LoadFromDisk();
        }
    }

    public bool IsThrottled(string? source, string? deviceIdentity = null, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        string sourceKey = NormalizeBucketKey("src", source);
        string? deviceKey = string.IsNullOrWhiteSpace(deviceIdentity) ? null : NormalizeBucketKey("dev", deviceIdentity);

        lock (_gate)
        {
            using var processLock = AcquireProcessLockLocked();
            if (_stateCorrupted || _persistenceFailed) return true;

            if (!string.IsNullOrWhiteSpace(_stateFilePath))
            {
                LoadFromDiskLocked();
                if (_stateCorrupted) return true;
            }

            bool changed = PurgeExpiredLocked(now);
            if (changed && !string.IsNullOrWhiteSpace(_stateFilePath))
            {
                SaveToDiskLocked();
                if (_persistenceFailed) return true;
            }

            if (_globalCount >= _maxFailuresGlobal || now < _globalLockedUntil)
                return true;

            if (_entries.TryGetValue(sourceKey, out var srcEntry) &&
                (srcEntry.Count >= MaxFailuresPerSource || now < srcEntry.LockedUntil))
                return true;

            if (deviceKey != null && _entries.TryGetValue(deviceKey, out var devEntry) &&
                (devEntry.Count >= MaxFailuresPerDevice || now < devEntry.LockedUntil))
                return true;

            // Fail closed when the bounded table is full rather than evicting live throttle records.
            if (!_entries.ContainsKey(sourceKey) && _entries.Count >= MaxTrackedSources)
                return true;

            return false;
        }
    }

    public void RecordFailure(string? source, string? deviceIdentity = null, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        string sourceKey = NormalizeBucketKey("src", source);
        string? deviceKey = string.IsNullOrWhiteSpace(deviceIdentity) ? null : NormalizeBucketKey("dev", deviceIdentity);

        lock (_gate)
        {
            using var processLock = AcquireProcessLockLocked();
            if (_stateCorrupted || _persistenceFailed) return;

            if (!string.IsNullOrWhiteSpace(_stateFilePath))
            {
                LoadFromDiskLocked();
                if (_stateCorrupted) return;
            }

            PurgeExpiredLocked(now);

            RecordBucketLocked(sourceKey, now);
            if (deviceKey != null) RecordBucketLocked(deviceKey, now);

            if (_globalWindowStart == DateTimeOffset.MinValue || now - _globalWindowStart > SourceFailureWindow)
            {
                _globalCount = 1;
                _globalWindowStart = now;
                _globalLockedUntil = DateTimeOffset.MinValue;
            }
            else
            {
                _globalCount++;
                if (_globalCount >= _maxFailuresGlobal)
                {
                    _globalLockedUntil = now.AddSeconds(60);
                }
            }

            if (!string.IsNullOrWhiteSpace(_stateFilePath))
            {
                SaveToDiskLocked();
            }
        }
    }

    /// <summary>
    /// Explicit administrative recovery to clear a corrupted or locked throttle store.
    /// Must never be reachable from unauthenticated network endpoints.
    /// </summary>
    public void ResetByAdministrator()
    {
        lock (_gate)
        {
            using var processLock = AcquireProcessLockLocked();
            if (!string.IsNullOrWhiteSpace(_stateFilePath) && processLock == null) return;
            _persistenceFailed = false;
            _entries.Clear();
            _globalCount = 0;
            _globalWindowStart = DateTimeOffset.MinValue;
            _globalLockedUntil = DateTimeOffset.MinValue;
            _stateCorrupted = false;
            _persistenceFailed = false;
            if (!string.IsNullOrWhiteSpace(_stateFilePath))
            {
                SaveToDiskLocked();
            }
        }
    }

    private void RecordBucketLocked(string key, DateTimeOffset now)
    {
        int nextCount;
        DateTimeOffset windowStart;
        if (!_entries.TryGetValue(key, out var existing) || now - existing.WindowStart > SourceFailureWindow)
        {
            if (!_entries.ContainsKey(key) && _entries.Count >= MaxTrackedSources) return;
            nextCount = 1;
            windowStart = now;
        }
        else
        {
            nextCount = existing.Count + 1;
            windowStart = existing.WindowStart;
        }

        TimeSpan cooldown = ComputeCooldown(nextCount);
        DateTimeOffset lockedUntil = cooldown > TimeSpan.Zero ? now.Add(cooldown) : DateTimeOffset.MinValue;
        _entries[key] = (nextCount, windowStart, lockedUntil);
    }

    private static string NormalizeBucketKey(string prefix, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return prefix + ":__unknown__";
        string cleaned = new(raw.Trim().Where(c => !char.IsControl(c)).Take(128).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? prefix + ":__unknown__" : prefix + ":" + cleaned;
    }

    private static TimeSpan ComputeCooldown(int failureCount) => failureCount switch
    {
        < 3 => TimeSpan.Zero,
        < 5 => TimeSpan.FromSeconds(5),
        < 7 => TimeSpan.FromSeconds(15),
        < 9 => TimeSpan.FromSeconds(60),
        _ => TimeSpan.FromSeconds(120)
    };

    private bool PurgeExpiredLocked(DateTimeOffset now)
    {
        bool changed = false;
        if (_globalWindowStart != DateTimeOffset.MinValue &&
            now - _globalWindowStart > SourceFailureWindow &&
            now >= _globalLockedUntil)
        {
            _globalCount = 0;
            _globalWindowStart = DateTimeOffset.MinValue;
            _globalLockedUntil = DateTimeOffset.MinValue;
            changed = true;
        }

        if (_entries.Count == 0) return changed;
        List<string>? expired = null;
        foreach (var kvp in _entries)
        {
            if (now - kvp.Value.WindowStart > SourceFailureWindow && now >= kvp.Value.LockedUntil)
            {
                (expired ??= new List<string>()).Add(kvp.Key);
            }
        }
        if (expired != null)
        {
            foreach (string key in expired) _entries.Remove(key);
            changed = true;
        }
        return changed;
    }

    private void LoadFromDisk()
    {
        lock (_gate)
        {
            using var processLock = AcquireProcessLockLocked();
            if (_persistenceFailed)
            {
                _stateCorrupted = true;
                return;
            }
            LoadFromDiskLocked();
        }
    }

    private static void EnsureNotSymlinkOrReparse(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget != null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new IOException($"Refusing to follow symbolic link or reparse point: {path}");
    }

    private FileStream? AcquireProcessLockLocked()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath)) return null;

        try
        {
            string? directory = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            string lockPath = _stateFilePath + ".lock";
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            if (OperatingSystem.IsLinux())
            {
                while (true)
                {
                    int fd = LinuxOpen(lockPath, O_RDWR | O_CREAT | O_NOFOLLOW | O_CLOEXEC, PrivateFileMode);
                    if (fd < 0)
                    {
                        int errno = Marshal.GetLastWin32Error();
                        throw new IOException($"Could not open throttle lock file '{lockPath}' (errno={errno}).");
                    }

                    if (LinuxFlock(fd, LOCK_EX | LOCK_NB) != 0)
                    {
                        int errno = Marshal.GetLastWin32Error();
                        LinuxClose(fd);
                        if ((errno == EAGAIN || errno == EINTR) && DateTime.UtcNow < deadline)
                        {
                            Thread.Sleep(25);
                            continue;
                        }
                        throw new IOException($"Could not acquire throttle lock file '{lockPath}' (errno={errno}).");
                    }

                    try { LinuxFchmod(fd, PrivateFileMode); } catch { }
                    try
                    {
                        return new FileStream(new SafeFileHandle((IntPtr)fd, ownsHandle: true), FileAccess.ReadWrite, 1, isAsync: false);
                    }
                    catch
                    {
                        LinuxClose(fd);
                        throw;
                    }
                }
            }

            while (true)
            {
                try
                {
                    EnsureNotSymlinkOrReparse(lockPath);
                    var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.WriteThrough);
                    try
                    {
                        var info = new FileInfo(lockPath);
                        if (info.LinkTarget != null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            stream.Dispose();
                            throw new IOException("Throttle lock file must not be a symbolic link or reparse point.");
                        }
                        if (OperatingSystem.IsLinux())
                            File.SetUnixFileMode(lockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    catch
                    {
                        stream.Dispose();
                        throw;
                    }
                    return stream;
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(25);
                }
            }
        }
        catch
        {
            _persistenceFailed = true;
            return null;
        }
    }

    private string IntegrityKeyPath => _stateFilePath + ".key";

    private byte[] GetOrCreateIntegrityKeyLocked()
    {
        if (_integrityKey != null) return _integrityKey;
        string keyPath = IntegrityKeyPath;
        EnsureNotSymlinkOrReparse(keyPath);
        if (File.Exists(keyPath))
        {
            return LoadIntegrityKeyLocked(keyPath);
        }

        byte[] freshKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (OperatingSystem.IsLinux())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                using var stream = new FileStream(keyPath, options);
                stream.Write(freshKey);
                stream.Flush(flushToDisk: true);
            }
            catch (IOException) when (File.Exists(keyPath))
            {
                return LoadIntegrityKeyLocked(keyPath);
            }

            if (OperatingSystem.IsLinux())
            {
                try { File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            else if (OperatingSystem.IsWindows())
            {
                TryApplyRestrictedWindowsFileAcl(keyPath);
            }
            _integrityKey = (byte[])freshKey.Clone();
            return _integrityKey;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(freshKey);
        }
    }

    private byte[] LoadIntegrityKeyLocked(string keyPath)
    {
        if (_integrityKey != null) return _integrityKey;
        EnsureNotSymlinkOrReparse(keyPath);
        if (!File.Exists(keyPath))
            throw new CryptographicException("Throttle integrity key is missing; refusing to trust unkeyed state.");
        byte[] key = File.ReadAllBytes(keyPath);
        if (key.Length != 32)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new CryptographicException("Throttle integrity key has an invalid length.");
        }
        if (OperatingSystem.IsLinux())
        {
            try { File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        }
        _integrityKey = key;
        return key;
    }

    private void LoadFromDiskLocked()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath) || !File.Exists(_stateFilePath)) return;
        try
        {
            var info = new FileInfo(_stateFilePath);
            if (info.LinkTarget != null || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > MaxStateFileBytes)
            {
                _stateCorrupted = true;
                return;
            }

            string json;
            using (var fs = new FileStream(_stateFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                json = reader.ReadToEnd();
            }

            var loaded = JsonSerializer.Deserialize<PersistedEnvelope>(json);
            if (loaded == null || loaded.Version != 2 || loaded.Entries == null ||
                loaded.GlobalCount < 0 || loaded.Entries.Count > MaxTrackedSources)
            {
                _stateCorrupted = true;
                return;
            }

            byte[] integrityKey = LoadIntegrityKeyLocked(IntegrityKeyPath);
            string expectedHash = ComputeEnvelopeIntegrityHex(loaded with { IntegritySha256Hex = null }, integrityKey);
            if (string.IsNullOrWhiteSpace(loaded.IntegritySha256Hex) ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(expectedHash),
                    Encoding.ASCII.GetBytes(loaded.IntegritySha256Hex.ToUpperInvariant())))
            {
                _stateCorrupted = true;
                return;
            }

            _entries.Clear();
            var now = DateTimeOffset.UtcNow;
            _globalCount = loaded.GlobalCount;
            _globalWindowStart = loaded.GlobalWindowStartTicksUtc > 0
                ? new DateTimeOffset(loaded.GlobalWindowStartTicksUtc, TimeSpan.Zero)
                : DateTimeOffset.MinValue;
            _globalLockedUntil = loaded.GlobalLockedUntilTicksUtc > 0
                ? new DateTimeOffset(loaded.GlobalLockedUntilTicksUtc, TimeSpan.Zero)
                : DateTimeOffset.MinValue;

            foreach (var kvp in loaded.Entries)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value.Count < 0)
                {
                    _stateCorrupted = true;
                    return;
                }
                var ws = new DateTimeOffset(kvp.Value.WindowStartTicksUtc, TimeSpan.Zero);
                var lu = kvp.Value.LockedUntilTicksUtc > 0
                    ? new DateTimeOffset(kvp.Value.LockedUntilTicksUtc, TimeSpan.Zero)
                    : DateTimeOffset.MinValue;
                if (now - ws <= SourceFailureWindow || now < lu)
                {
                    _entries[kvp.Key] = (kvp.Value.Count, ws, lu);
                }
            }
        }
        catch
        {
            // Fail closed on corrupt or unreadable throttle state; never silently reset attempt history.
            _stateCorrupted = true;
        }
    }

    private void SaveToDiskLocked()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath)) return;
        string? tempPath = null;
        try
        {
            string? dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
                if (OperatingSystem.IsWindows())
                {
                    TryApplyRestrictedWindowsDirectoryAcl(dir);
                }
                else if (OperatingSystem.IsLinux())
                {
                    try
                    {
                        // Never chmod shared system temp directories such as /tmp.
                        string normalizedDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        string normalizedTemp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        if (!string.Equals(normalizedDir, normalizedTemp, StringComparison.Ordinal))
                        {
                            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                        }
                    }
                    catch { }
                }
            }

            var payloadEntries = new Dictionary<string, PersistedEntry>(_entries.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _entries)
            {
                payloadEntries[kvp.Key] = new PersistedEntry(
                    kvp.Value.Count,
                    kvp.Value.WindowStart.UtcTicks,
                    kvp.Value.LockedUntil == DateTimeOffset.MinValue ? 0 : kvp.Value.LockedUntil.UtcTicks);
            }

            var unsigned = new PersistedEnvelope(
                Version: 2,
                GlobalCount: _globalCount,
                GlobalWindowStartTicksUtc: _globalWindowStart == DateTimeOffset.MinValue ? 0 : _globalWindowStart.UtcTicks,
                GlobalLockedUntilTicksUtc: _globalLockedUntil == DateTimeOffset.MinValue ? 0 : _globalLockedUntil.UtcTicks,
                Entries: payloadEntries,
                IntegritySha256Hex: null);

            byte[] integrityKey = GetOrCreateIntegrityKeyLocked();
            var signed = unsigned with { IntegritySha256Hex = ComputeEnvelopeIntegrityHex(unsigned, integrityKey) };

            tempPath = _stateFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var fileOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 4096,
                Options = FileOptions.WriteThrough
            };
            if (OperatingSystem.IsLinux())
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var fs = new FileStream(tempPath, fileOptions))
            using (var writer = new StreamWriter(fs, Encoding.UTF8))
            {
                writer.Write(JsonSerializer.Serialize(signed));
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }

            if (OperatingSystem.IsLinux())
            {
                try { File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            else if (OperatingSystem.IsWindows())
            {
                TryApplyRestrictedWindowsFileAcl(tempPath);
            }

            File.Move(tempPath, _stateFilePath, overwrite: true);
            _persistenceFailed = false;
        }
        catch
        {
            _persistenceFailed = true;
            if (tempPath != null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
    }

    private static string ComputeEnvelopeIntegrityHex(PersistedEnvelope unsignedEnvelope, byte[] integrityKey)
    {
        if (integrityKey == null || integrityKey.Length != 32)
            throw new CryptographicException("Throttle integrity key is unavailable.");
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(unsignedEnvelope);
        try
        {
            return Convert.ToHexString(HMACSHA256.HashData(integrityKey, jsonBytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(jsonBytes);
        }
    }

    private static void TryApplyRestrictedWindowsDirectoryAcl(string dirPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // Never alter the ACL of a shared system temp directory.
            string normalizedDir = Path.GetFullPath(dirPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedTemp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normalizedDir, normalizedTemp, StringComparison.OrdinalIgnoreCase)) return;

            var dirInfo = new DirectoryInfo(dirPath);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            if (currentSid != null && !currentSid.Equals(systemSid) && !currentSid.Equals(adminsSid))
            {
                security.AddAccessRule(new FileSystemAccessRule(currentSid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            }
            dirInfo.SetAccessControl(security);
        }
        catch { }
    }

    private static void TryApplyRestrictedWindowsFileAcl(string filePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var fileInfo = new FileInfo(filePath);
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            if (currentSid != null && !currentSid.Equals(systemSid) && !currentSid.Equals(adminsSid))
            {
                security.AddAccessRule(new FileSystemAccessRule(currentSid, FileSystemRights.FullControl, AccessControlType.Allow));
            }
            fileInfo.SetAccessControl(security);
        }
        catch { }
    }
}
