using System;
using System.Collections.Concurrent;
<<<<<<< HEAD
using System.IO;
=======
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
<<<<<<< HEAD
using Tether.CommunicationService.Security;
=======
using System.Text.Json;
using Tether.Shared.Logging;
using Tether.Shared.Security;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

namespace Tether.CommunicationService.FileTransfer;

public class TokenStore
{
<<<<<<< HEAD
    private sealed record TokenMetaData(DateTimeOffset Expiry, string? DeviceFingerprint);
=======
    private sealed record TokenMetaData(DateTimeOffset Expiry, string? DeviceFingerprint, IReadOnlySet<string> Capabilities);

    private static readonly TimeSpan LocalUiTokenLifetime = TimeSpan.FromDays(7);

    // LOCAL_UI is a first-party local identity. It gets explicit grants only; no wildcard.
    private static readonly string[] LocalUiCapabilities =
        { "FILES", "INPUT", "APP_MANAGEMENT", "NOTIFICATIONS", "MEDIA" };
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

    private readonly ConcurrentDictionary<string, TokenMetaData> _tokens = new(StringComparer.Ordinal);
    private string? _localUiToken;
    private readonly object _lock = new();
<<<<<<< HEAD

    private static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tether");
    private static readonly string LocalTokenFile = Path.Combine(DataDir, "local_ui_token.txt");

    // FIX: WTSGetActiveConsoleSessionId is exported by kernel32.dll, NOT wtsapi32.dll
=======
    private readonly string _dataDir;
    private readonly string _localTokenFile;
    private readonly ITetherLogger? _logger;

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

<<<<<<< HEAD
    public string GenerateToken(TimeSpan validFor, string? deviceFingerprint = null)
=======
    public TokenStore() : this(null, null)
    {
    }

    public TokenStore(string? customDataDir, ITetherLogger? logger = null)
    {
        _logger = logger;
        _dataDir = customDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tether");
        _localTokenFile = customDataDir == null
            ? LocalUiTokenFile.DefaultPath
            : Path.Combine(_dataDir, "local_ui_token.dat");
    }

    private void Warn(string message)
    {
        _logger?.Warning(message);
        Debug.WriteLine(message);
        if (_logger == null) Console.Error.WriteLine(message);
    }

    public string GenerateToken(TimeSpan validFor, string? deviceFingerprint = null, IEnumerable<string>? capabilities = null)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    {
        byte[] bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        var token = Convert.ToHexString(bytes).ToLowerInvariant();

<<<<<<< HEAD
        _tokens[token] = new TokenMetaData(DateTimeOffset.UtcNow.Add(validFor), deviceFingerprint);
=======
        var capSet = capabilities != null
            ? new HashSet<string>(capabilities.Where(c => !string.IsNullOrWhiteSpace(c)), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Never issue a wildcard grant, even if a caller passes one.
        capSet.Remove("*");

        _tokens[token] = new TokenMetaData(DateTimeOffset.UtcNow.Add(validFor), deviceFingerprint, capSet);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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

<<<<<<< HEAD
            Directory.CreateDirectory(DataDir);

            if (File.Exists(LocalTokenFile))
            {
                try
                {
                    EnsureFileAcl(LocalTokenFile);
                    var existing = File.ReadAllText(LocalTokenFile).Trim();
                    if (!string.IsNullOrEmpty(existing) && existing.Length >= 32)
                    {
                        _localUiToken = existing;
                        _tokens[_localUiToken] = new TokenMetaData(DateTimeOffset.UtcNow.AddDays(7), "LOCAL_UI");
                        return _localUiToken;
                    }
                }
                catch { }
=======
            Directory.CreateDirectory(_dataDir);

            // Establish and read back the directory security descriptor before either loading
            // or creating persisted secret material. If this fails, do not read an existing file
            // from a directory whose ACL we could not prove safe.
            bool directorySecured = false;
            try
            {
                EnsureDirectoryAclOrThrow(_dataDir);
                directorySecured = VerifyDirectoryAcl(_dataDir);
                if (!directorySecured)
                {
                    throw new IOException("Token directory security descriptor failed read-back verification.");
                }
            }
            catch (Exception ex)
            {
                Warn($"TokenStore: Could not secure and verify token directory '{_dataDir}'. Persisted LOCAL_UI token access is disabled for this process. {ex.Message}");
            }

            if (directorySecured && TryLoadPersistedLocalToken(out var persisted))
            {
                _localUiToken = persisted.Token;
                _tokens[_localUiToken] = new TokenMetaData(
                    persisted.ExpiresUtc,
                    "LOCAL_UI",
                    new HashSet<string>(LocalUiCapabilities, StringComparer.OrdinalIgnoreCase));
                return _localUiToken;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            }

            byte[] bytes = new byte[32];
            RandomNumberGenerator.Fill(bytes);
            _localUiToken = Convert.ToHexString(bytes).ToLowerInvariant();
<<<<<<< HEAD

            try
            {
                File.WriteAllText(LocalTokenFile, _localUiToken);
                EnsureFileAcl(LocalTokenFile);
            }
            catch { }

            _tokens[_localUiToken] = new TokenMetaData(DateTimeOffset.UtcNow.AddDays(7), "LOCAL_UI");
=======
            var expiry = DateTimeOffset.UtcNow.Add(LocalUiTokenLifetime);

            if (directorySecured)
            {
                try
                {
                    PersistLocalToken(_localUiToken, expiry);
                }
                catch (Exception ex)
                {
                    // Fail closed: the token remains usable only for this process lifetime. It is
                    // never written anywhere with weaker protections, and the failure is logged.
                    Warn($"TokenStore: LOCAL_UI token was not persisted because secure storage could not be established. {ex.Message}");
                }
            }
            else
            {
                // Do not attempt a best-effort read or write after ACL verification failed.
                // The in-memory token is process-local and will not survive a restart.
                Warn("TokenStore: LOCAL_UI token is ephemeral because the token directory ACL could not be verified.");
            }

            _tokens[_localUiToken] = new TokenMetaData(
                expiry,
                "LOCAL_UI",
                new HashSet<string>(LocalUiCapabilities, StringComparer.OrdinalIgnoreCase));
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            return _localUiToken;
        }
    }

<<<<<<< HEAD
    public static void RefreshLocalUiTokenAcl()
    {
        if (File.Exists(LocalTokenFile))
        {
            EnsureFileAcl(LocalTokenFile);
        }
    }

=======
    /// <summary>Explicitly rotates the LOCAL_UI token and atomically replaces the persisted copy.</summary>
    public string RotateLocalUiToken()
    {
        lock (_lock)
        {
            byte[] bytes = new byte[32];
            RandomNumberGenerator.Fill(bytes);
            string rotated = Convert.ToHexString(bytes).ToLowerInvariant();
            var expiry = DateTimeOffset.UtcNow.Add(LocalUiTokenLifetime);

            PersistLocalToken(rotated, expiry);

            if (!string.IsNullOrEmpty(_localUiToken))
            {
                _tokens.TryRemove(_localUiToken, out _);
            }
            _localUiToken = rotated;
            _tokens[rotated] = new TokenMetaData(
                expiry,
                "LOCAL_UI",
                new HashSet<string>(LocalUiCapabilities, StringComparer.OrdinalIgnoreCase));
            return rotated;
        }
    }

    /// <summary>Revokes the LOCAL_UI token in memory and removes the persisted copy.</summary>
    public void RevokeLocalUiToken()
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(_localUiToken))
            {
                _tokens.TryRemove(_localUiToken, out _);
                _localUiToken = null;
            }

            if (File.Exists(_localTokenFile))
            {
                try
                {
                    File.Delete(_localTokenFile);
                }
                catch (Exception ex)
                {
                    // A file that cannot be removed must not remain loadable after restart.
                    try { File.WriteAllBytes(_localTokenFile, Array.Empty<byte>()); }
                    catch { }
                    Warn($"TokenStore: Could not delete revoked LOCAL_UI token file. {ex.Message}");
                }
            }
        }
    }

    private bool TryLoadPersistedLocalToken(out LocalUiTokenRecord persisted)
    {
        persisted = null!;
        if (!File.Exists(_localTokenFile)) return false;

        try
        {
            if (!EnsureFileAcl(_localTokenFile))
            {
                Warn("TokenStore: Persisted LOCAL_UI token file has an invalid security descriptor. Refusing to load it.");
                return false;
            }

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
        byte[]? plain = null;
        byte[]? protectedBytes = null;
        string? tempFile = null;
        try
        {
            // The directory must already be restricted before the secret exists.
            EnsureDirectoryAclOrThrow(_dataDir);

            plain = JsonSerializer.SerializeToUtf8Bytes(new LocalUiTokenRecord(token, expiry));
            protectedBytes = LocalUiTokenFile.Protect(plain);

            tempFile = Path.Combine(
                _dataDir,
                "." + Path.GetFileName(_localTokenFile) + "." + Guid.NewGuid().ToString("N") + ".tmp");

            // Create the temporary file with the final restrictive descriptor already applied.
            var tempInfo = new FileInfo(tempFile);
            using (var stream = tempInfo.Create(
                FileMode.CreateNew,
                FileSystemRights.FullControl,
                FileShare.None,
                4096,
                FileOptions.WriteThrough,
                CreateLocalTokenFileSecurity()))
            {
                stream.Write(protectedBytes, 0, protectedBytes.Length);
                stream.Flush(flushToDisk: true);
            }

            if (!VerifyFileAcl(tempFile))
            {
                throw new IOException("Temporary token file did not retain its restrictive security descriptor.");
            }

            if (File.Exists(_localTokenFile))
            {
                File.SetAttributes(_localTokenFile, FileAttributes.Normal);
            }

            // Atomic same-volume replacement. The replacement inherits the temp file's descriptor.
            File.Move(tempFile, _localTokenFile, overwrite: true);
            tempFile = null;

            if (!VerifyFileAcl(_localTokenFile))
            {
                try { File.Delete(_localTokenFile); } catch { }
                throw new IOException("Persisted token file did not retain its restrictive security descriptor.");
            }
        }
        finally
        {
            if (plain != null) CryptographicOperations.ZeroMemory(plain);
            if (protectedBytes != null) CryptographicOperations.ZeroMemory(protectedBytes);
            if (tempFile != null)
            {
                try { File.Delete(tempFile); } catch { }
            }
        }
    }

    public static bool RefreshLocalUiTokenAcl()
    {
        string file = LocalUiTokenFile.DefaultPath;
        return File.Exists(file) && EnsureFileAcl(file);
    }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
<<<<<<< HEAD
                        if (metadata.DeviceFingerprint != null &&
                            !string.Equals(metadata.DeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal))
=======
                        if (!string.Equals(metadata.DeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal))
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                        {
                            return false;
                        }
                    }
                    else
                    {
<<<<<<< HEAD
                        if (metadata.DeviceFingerprint != null &&
                            string.Equals(metadata.DeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal))
                        {
                            return false;
                        }
                        if (metadata.DeviceFingerprint != null &&
=======
                        if (string.IsNullOrEmpty(metadata.DeviceFingerprint) ||
                            string.Equals(metadata.DeviceFingerprint, "LOCAL_UI", StringComparison.Ordinal) ||
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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

<<<<<<< HEAD
    public bool TryGetTokenMetadata(string token, out (DateTimeOffset Expiry, string? DeviceFingerprint) metadata)
=======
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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    {
        metadata = default;
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (_tokens.TryGetValue(token, out var data))
        {
<<<<<<< HEAD
            metadata = (data.Expiry, data.DeviceFingerprint);
=======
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
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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

<<<<<<< HEAD
    public static void EnsureFileAcl(string filePath)
=======
    /// <summary>
    /// Applies the restrictive LOCAL_UI token file descriptor. Returns false if the descriptor
    /// could not be applied or the result does not meet the required policy; callers must treat
    /// that as a failure (never read or persist the secret).
    /// </summary>
    public static bool EnsureFileAcl(string filePath)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    {
        try
        {
            var fi = new FileInfo(filePath);
<<<<<<< HEAD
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
=======
            if (!fi.Exists) return false;

            fi.Attributes = FileAttributes.Normal;
            fi.SetAccessControl(CreateLocalTokenFileSecurity());
            return VerifyFileAcl(filePath);
        }
        catch
        {
            return false;
        }
    }

    internal static FileSecurity CreateLocalTokenFileSecurity()
    {
        var sec = new FileSecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        sec.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(adminSid, FileSystemRights.FullControl, AccessControlType.Allow));

        // The desktop UI runs as the active console user and needs read access to the bearer token.
        var consoleUserSid = GetActiveConsoleUserSid();
        if (consoleUserSid != null)
        {
            sec.AddAccessRule(new FileSystemAccessRule(consoleUserSid, FileSystemRights.Read, AccessControlType.Allow));
        }

        // A non-SYSTEM service account (development/standalone runs) needs to write its own file.
        var currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
        if (currentSid != null &&
            !currentSid.IsWellKnown(WellKnownSidType.LocalSystemSid) &&
            !currentSid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
        {
            sec.AddAccessRule(new FileSystemAccessRule(currentSid, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        return sec;
    }

    internal static void EnsureDirectoryAclOrThrow(string dir)
    {
        var di = new DirectoryInfo(dir);
        if (!di.Exists) throw new DirectoryNotFoundException(dir);
        if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Token directory must not be a reparse point.");

        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        sec.AddAccessRule(new FileSystemAccessRule(
            systemSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(
            adminSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));

        var consoleUserSid = GetActiveConsoleUserSid();
        if (consoleUserSid != null)
        {
            sec.AddAccessRule(new FileSystemAccessRule(
                consoleUserSid, FileSystemRights.Read, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        var currentSid = System.Security.Principal.WindowsIdentity.GetCurrent().User;
        if (currentSid != null &&
            !currentSid.IsWellKnown(WellKnownSidType.LocalSystemSid) &&
            !currentSid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
        {
            sec.AddAccessRule(new FileSystemAccessRule(
                currentSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        di.SetAccessControl(sec);
        if (!VerifyDirectoryAcl(dir))
        {
            throw new IOException("Token directory did not retain its restrictive security descriptor.");
        }
    }

    /// <summary>
    /// Verifies the directory that contains LOCAL_UI token material. Inheritance and broad
    /// writable principals are forbidden; SYSTEM and Administrators must retain full control.
    /// </summary>
    internal static bool VerifyDirectoryAcl(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            if (!di.Exists || (di.Attributes & FileAttributes.ReparsePoint) != 0) return false;

            var sec = di.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            if (!sec.AreAccessRulesProtected) return false;

            var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner == null ||
                !(owner.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                  owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                  IsCurrentProcessUser(owner)))
            {
                return false;
            }

            bool systemFullControl = false;
            bool administratorsFullControl = false;
            foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow || rule.FileSystemRights == 0) continue;

                if (HasWriteRights(rule.FileSystemRights) && IsBroadPrincipal(rule.IdentityReference))
                {
                    return false;
                }

                if (rule.IdentityReference is not SecurityIdentifier sid) continue;
                bool fullControl = (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl;
                if (!fullControl) continue;

                if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)) systemFullControl = true;
                if (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) administratorsFullControl = true;
            }

            return systemFullControl && administratorsFullControl;
        }
        catch
        {
            return false;
        }
    }

    internal static bool VerifyFileAcl(string filePath)
    {
        try
        {
            var fi = new FileInfo(filePath);
            if (!fi.Exists) return false;

            var sec = fi.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            if (!sec.AreAccessRulesProtected) return false;

            var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner == null) return false;

            bool ownerTrusted =
                owner.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                IsCurrentProcessUser(owner);
            if (!ownerTrusted) return false;

            foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if (rule.FileSystemRights == 0) continue;
                if (!HasWriteRights(rule.FileSystemRights)) continue;
                if (IsBroadPrincipal(rule.IdentityReference)) return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsCurrentProcessUser(SecurityIdentifier sid)
    {
        try
        {
            var current = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            return current != null && current.Equals(sid);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsBroadPrincipal(IdentityReference identity)
    {
        if (identity is not SecurityIdentifier sid) return false;
        return sid.IsWellKnown(WellKnownSidType.WorldSid) ||
               sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
               sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid) ||
               sid.IsWellKnown(WellKnownSidType.BuiltinGuestsSid) ||
               sid.IsWellKnown(WellKnownSidType.NetworkSid) ||
               sid.IsWellKnown(WellKnownSidType.AnonymousSid);
    }

    private static bool HasWriteRights(FileSystemRights rights)
    {
        const FileSystemRights writeMask =
            FileSystemRights.WriteData |
            FileSystemRights.AppendData |
            FileSystemRights.WriteExtendedAttributes |
            FileSystemRights.WriteAttributes |
            FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions |
            FileSystemRights.TakeOwnership;

        return (rights & writeMask) != 0;
    }
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
