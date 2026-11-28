using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Tether.Shared.Security;

namespace Tether.CommunicationService.FileTransfer;

public class TokenStore
{
    private sealed record TokenMetaData(DateTimeOffset Expiry, string? DeviceFingerprint, IReadOnlySet<string> Capabilities);

    private static readonly TimeSpan LocalUiTokenLifetime = TimeSpan.FromDays(7);

    // LOCAL_UI is a first-party local identity. It gets explicit grants only; no wildcard.
    private static readonly string[] LocalUiCapabilities =
        { "FILES", "INPUT", "APP_MANAGEMENT", "NOTIFICATIONS", "MEDIA" };

    private readonly ConcurrentDictionary<string, TokenMetaData> _tokens = new(StringComparer.Ordinal);
    private string? _localUiToken;
    private readonly object _lock = new();
    private readonly string _dataDir;
    private readonly string _localTokenFile;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public TokenStore() : this(null)
    {
    }

    public TokenStore(string? customDataDir)
    {
        _dataDir = customDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tether");
        _localTokenFile = customDataDir == null
            ? LocalUiTokenFile.DefaultPath
            : Path.Combine(_dataDir, "local_ui_token.dat");
    }

    public string GenerateToken(TimeSpan validFor, string? deviceFingerprint = null, IEnumerable<string>? capabilities = null)
    {
        byte[] bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        var token = Convert.ToHexString(bytes).ToLowerInvariant();

        var capSet = capabilities != null
            ? new HashSet<string>(capabilities.Where(c => !string.IsNullOrWhiteSpace(c)), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Never issue a wildcard grant, even if a caller passes one.
        capSet.Remove("*");

        _tokens[token] = new TokenMetaData(DateTimeOffset.UtcNow.Add(validFor), deviceFingerprint, capSet);
        Cleanup();
        return token;
    }

    public string GetOrCreateLocalUiToken()
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(_localUiToken) && ValidateToken(_localUiToken, "LOCAL_UI"))
            {
                return _localUiToken;
            }

            Directory.CreateDirectory(_dataDir);

            if (TryLoadPersistedLocalToken(out var persisted))
            {
                _localUiToken = persisted.Token;
                _tokens[_localUiToken] = new TokenMetaData(
                    persisted.ExpiresUtc,
                    "LOCAL_UI",
                    new HashSet<string>(LocalUiCapabilities, StringComparer.OrdinalIgnoreCase));
                return _localUiToken;
            }

            byte[] bytes = new byte[32];
            RandomNumberGenerator.Fill(bytes);
            _localUiToken = Convert.ToHexString(bytes).ToLowerInvariant();
            var expiry = DateTimeOffset.UtcNow.Add(LocalUiTokenLifetime);

            PersistLocalToken(_localUiToken, expiry);

            _tokens[_localUiToken] = new TokenMetaData(
                expiry,
                "LOCAL_UI",
                new HashSet<string>(LocalUiCapabilities, StringComparer.OrdinalIgnoreCase));
            return _localUiToken;
        }
    }

    private bool TryLoadPersistedLocalToken(out LocalUiTokenRecord persisted)
    {
        persisted = null!;
        if (!File.Exists(_localTokenFile)) return false;

        try
        {
            EnsureFileAcl(_localTokenFile);
            if (!LocalUiTokenFile.TryReadToken(_localTokenFile, out var record) || record == null)
            {
                return false;
            }

            persisted = record;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void PersistLocalToken(string token, DateTimeOffset expiry)
    {
        try
        {
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new LocalUiTokenRecord(token, expiry));
            try
            {
                byte[] protectedBytes = LocalUiTokenFile.Protect(plain);
                string tempFile = _localTokenFile + ".tmp";
                File.WriteAllBytes(tempFile, protectedBytes);
                File.Move(tempFile, _localTokenFile, overwrite: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }

            EnsureFileAcl(_localTokenFile);
        }
        catch
        {
            // The in-memory token still works for this process lifetime; persistence is best-effort.
        }
    }

    public static void RefreshLocalUiTokenAcl()
    {
        string file = LocalUiTokenFile.DefaultPath;
        if (File.Exists(file))
        {
            EnsureFileAcl(file);
        }
    }

    public bool ValidateToken(string token, string? expectedDeviceFingerprint = null)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;

        if (_tokens.TryGetValue(token, out var metadata))
        {
            if (DateTimeOffset.UtcNow <= metadata.Expiry)
            {
                if (expectedDeviceFingerprint != null)
                {
                    if (string.Equals(expectedDeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal))
                    {
                        if (!string.Equals(metadata.DeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal))
                        {
                            return false;
                        }
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(metadata.DeviceFingerprint) ||
                            string.Equals(metadata.DeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal) ||
                            !string.Equals(metadata.DeviceFingerprint, expectedDeviceFingerprint, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
            _tokens.TryRemove(token, out _);
        }
        return false;
    }

    public bool ValidateToken(string token, string? expectedDeviceFingerprint, string requiredCapability)
    {
        if (!ValidateToken(token, expectedDeviceFingerprint)) return false;
        if (!string.IsNullOrEmpty(requiredCapability))
        {
            if (_tokens.TryGetValue(token, out var meta))
            {
                return meta.Capabilities.Contains(requiredCapability);
            }
            return false;
        }
        return true;
    }

    public bool TryGetTokenMetadata(string token, out (DateTimeOffset Expiry, string? DeviceFingerprint, IReadOnlySet<string> Capabilities) metadata)
    {
        metadata = default;
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (_tokens.TryGetValue(token, out var data))
        {
            metadata = (data.Expiry, data.DeviceFingerprint, data.Capabilities);
            return true;
        }
        return false;
    }

    public bool TryGetTokenMetadata(string token, out DateTimeOffset expiry, out string? deviceFingerprint, out IReadOnlySet<string> capabilities)
    {
        expiry = default;
        deviceFingerprint = null;
        capabilities = new HashSet<string>();
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (_tokens.TryGetValue(token, out var data))
        {
            expiry = data.Expiry;
            deviceFingerprint = data.DeviceFingerprint;
            capabilities = data.Capabilities;
            return true;
        }
        return false;
    }

    public bool RevokeToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        return _tokens.TryRemove(token, out _);
    }

    private void Cleanup()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _tokens)
        {
            if (now > kvp.Value.Expiry)
            {
                _tokens.TryRemove(kvp.Key, out _);
            }
        }
    }

    public static SecurityIdentifier? GetActiveConsoleUserSid()
    {
        // 1. Try active console session first
        try
        {
            uint consoleSessionId = WTSGetActiveConsoleSessionId();
            if (consoleSessionId != 0xFFFFFFFF && TryGetSidFromSession(consoleSessionId, out var sid))
            {
                return sid;
            }
        }
        catch { }

        // 2. Fallback: Search common interactive user session IDs (e.g., Session 1 to 10)
        for (uint s = 1; s <= 10; s++)
        {
            try
            {
                if (TryGetSidFromSession(s, out var sid))
                {
                    return sid;
                }
            }
            catch { }
        }

        return null;
    }

    private static bool TryGetSidFromSession(uint sessionId, out SecurityIdentifier? userSid)
    {
        userSid = null;
        if (WTSQueryUserToken(sessionId, out IntPtr hToken))
        {
            try
            {
                using var wi = new System.Security.Principal.WindowsIdentity(hToken);
                if (wi.User != null &&
                    !wi.User.IsWellKnown(WellKnownSidType.LocalSystemSid))
                {
                    userSid = wi.User;
                    return true;
                }
            }
            finally
            {
                CloseHandle(hToken);
            }
        }
        return false;
    }

    public static void EnsureFileAcl(string filePath)
    {
        try
        {
            var fi = new FileInfo(filePath);
            if (fi.Exists)
            {
                fi.Attributes = FileAttributes.Normal;
            }

            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            sec.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl, AccessControlType.Allow));

            // Grant Read strictly to the active logged-in desktop user
            var consoleUserSid = GetActiveConsoleUserSid();
            if (consoleUserSid != null)
            {
                sec.AddAccessRule(new FileSystemAccessRule(consoleUserSid, FileSystemRights.Read, AccessControlType.Allow));
            }

            try
            {
                var currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
                if (currentSid != null &&
                    !currentSid.IsWellKnown(WellKnownSidType.LocalSystemSid) &&
                    !currentSid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
                {
                    sec.AddAccessRule(new FileSystemAccessRule(currentSid, FileSystemRights.FullControl, AccessControlType.Allow));
                }
            }
            catch { }

            fi.SetAccessControl(sec);
        }
        catch { }
    }
}
