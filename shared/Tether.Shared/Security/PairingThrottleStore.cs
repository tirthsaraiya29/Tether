using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Tether.Shared.Security;

/// <summary>
/// Thread-safe, optionally persistent per-source pairing failure tracker with escalating
/// cooldowns and bounded capacity. Prevents service/daemon restarts from resetting pairing
/// rate limits while avoiding permanent lockouts.
/// </summary>
public sealed class PairingThrottleStore
{
    public const int MaxFailuresPerSource = 10;
    public const int MaxTrackedSources = 1024;
    public static readonly TimeSpan SourceFailureWindow = TimeSpan.FromMinutes(10);

    private sealed record PersistedEntry(int Count, long WindowStartTicksUtc, long LockedUntilTicksUtc);

    private readonly string? _stateFilePath;
    private readonly object _gate = new();
    private readonly Dictionary<string, (int Count, DateTimeOffset WindowStart, DateTimeOffset LockedUntil)> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    public PairingThrottleStore(string? stateFilePath = null)
    {
        _stateFilePath = stateFilePath;
        LoadFromDisk();
    }

    public bool IsThrottled(string source, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrEmpty(source)) return false;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            bool changed = PurgeExpiredLocked(now);
            if (changed) SaveToDiskLocked();

            if (_entries.TryGetValue(source, out var entry))
            {
                return entry.Count >= MaxFailuresPerSource || now < entry.LockedUntil;
            }

            // Fail closed when the bounded table is full rather than evicting live throttle records.
            return _entries.Count >= MaxTrackedSources;
        }
    }

    public void RecordFailure(string source, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrEmpty(source)) return;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            PurgeExpiredLocked(now);

            int nextCount;
            DateTimeOffset windowStart;
            if (!_entries.TryGetValue(source, out var existing) || now - existing.WindowStart > SourceFailureWindow)
            {
                if (!existing.Equals(default) || _entries.Count < MaxTrackedSources)
                {
                    nextCount = 1;
                    windowStart = now;
                }
                else
                {
                    return;
                }
            }
            else
            {
                nextCount = existing.Count + 1;
                windowStart = existing.WindowStart;
            }

            TimeSpan cooldown = ComputeCooldown(nextCount);
            DateTimeOffset lockedUntil = cooldown > TimeSpan.Zero ? now.Add(cooldown) : DateTimeOffset.MinValue;
            _entries[source] = (nextCount, windowStart, lockedUntil);
            SaveToDiskLocked();
        }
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
        if (_entries.Count == 0) return false;
        List<string>? expired = null;
        foreach (var kvp in _entries)
        {
            if (now - kvp.Value.WindowStart > SourceFailureWindow && now >= kvp.Value.LockedUntil)
            {
                (expired ??= new List<string>()).Add(kvp.Key);
            }
        }
        if (expired == null) return false;
        foreach (string key in expired) _entries.Remove(key);
        return true;
    }

    private void LoadFromDisk()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath) || !File.Exists(_stateFilePath)) return;
        try
        {
            var info = new FileInfo(_stateFilePath);
            if (info.LinkTarget != null || (info.Attributes & FileAttributes.ReparsePoint) != 0) return;

            string json = File.ReadAllText(_stateFilePath);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, PersistedEntry>>(json);
            if (loaded == null) return;

            var now = DateTimeOffset.UtcNow;
            foreach (var kvp in loaded)
            {
                if (_entries.Count >= MaxTrackedSources) break;
                if (string.IsNullOrWhiteSpace(kvp.Key)) continue;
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
            // Ignore malformed throttle file; start clean rather than crashing service startup.
        }
    }

    private void SaveToDiskLocked()
    {
        if (string.IsNullOrWhiteSpace(_stateFilePath)) return;
        try
        {
            string? dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var payload = new Dictionary<string, PersistedEntry>(_entries.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in _entries)
            {
                payload[kvp.Key] = new PersistedEntry(
                    kvp.Value.Count,
                    kvp.Value.WindowStart.UtcTicks,
                    kvp.Value.LockedUntil == DateTimeOffset.MinValue ? 0 : kvp.Value.LockedUntil.UtcTicks);
            }

            string tempPath = _stateFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(payload));
            if (OperatingSystem.IsLinux())
            {
                try { File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            File.Move(tempPath, _stateFilePath, overwrite: true);
        }
        catch
        {
            // Persistence failure must not crash pairing; in-memory throttle remains active.
        }
    }
}
