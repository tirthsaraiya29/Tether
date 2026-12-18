using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace Tether.Shared.Security;

/// <summary>
/// Shared verification for first-party Windows process images. A process is trusted when it is
/// the expected ImagePath and either its Authenticode publisher is the Tether publisher, or it is
/// an unsigned portable/development build located in a directory the connecting user cannot modify.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ProcessImageTrust
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Resolves the process that owns the connected pipe from the pipe handle itself. The image
    /// path is read from that exact PID's process handle, so an unrelated same-named process is
    /// never accepted. Re-reads the owning PID afterwards to detect PID reuse.
    /// </summary>
    public static bool TryGetConnectedPipeServerIdentity(
        IntPtr pipeHandle,
        out uint processId,
        out string imagePath,
        out uint sessionId)
    {
        processId = 0;
        imagePath = "";
        sessionId = 0xFFFFFFFF;

        if (pipeHandle == IntPtr.Zero || !OperatingSystem.IsWindows()) return false;
        if (!GetNamedPipeServerProcessId(pipeHandle, out uint pid) || pid == 0) return false;

        IntPtr processHandle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (processHandle == IntPtr.Zero) return false;

        try
        {
            var buffer = new StringBuilder(1024);
            uint size = (uint)buffer.Capacity;
            if (!QueryFullProcessImageName(processHandle, 0, buffer, ref size)) return false;

            string image = Path.GetFullPath(buffer.ToString());
            if (!ProcessIdToSessionId(pid, out uint session)) return false;

            // If the original process exited and the PID was reused between the two calls, the
            // component that owns the pipe is no longer the process we inspected.
            if (!GetNamedPipeServerProcessId(pipeHandle, out uint currentPid) || currentPid != pid)
            {
                return false;
            }

            processId = pid;
            imagePath = image;
            sessionId = session;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            CloseHandle(processHandle);
        }
    }

    public static bool IsConnectedPipeServerTrusted(
        IntPtr pipeHandle,
        string expectedImagePath,
        string? clientSid,
        bool requireSessionZero = true)
    {
        if (!TryGetConnectedPipeServerIdentity(pipeHandle, out _, out string imagePath, out uint sessionId))
        {
            return false;
        }

        if (requireSessionZero && sessionId != 0) return false;

        try
        {
            if (!string.Equals(imagePath, Path.GetFullPath(expectedImagePath), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        return IsTrustedImage(imagePath, clientSid);
    }

    /// <summary>
    /// Reads a Windows service's registered ImagePath and resolves it to a canonical local path.
    /// Returns null when the service is not registered or the value is not an absolute path.
    /// </summary>
    public static string? GetRegisteredServiceImagePath(string serviceName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + serviceName);
            return ResolveExecutablePath(key?.GetValue("ImagePath") as string);
        }
        catch
        {
            return null;
        }
    }

    public static string? ResolveExecutablePath(string? rawImagePath)
    {
        if (string.IsNullOrWhiteSpace(rawImagePath)) return null;

        string value = rawImagePath.Trim();
        if (value.StartsWith("\"", StringComparison.Ordinal))
        {
            int close = value.IndexOf('"', 1);
            if (close <= 1) return null;
            value = value.Substring(1, close - 1);
        }
        else
        {
            int exeIndex = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIndex > 0) value = value.Substring(0, exeIndex + 4);
        }

        try { value = Environment.ExpandEnvironmentVariables(value); }
        catch { return null; }

        const string systemRootPrefix = @"\SystemRoot\";
        if (value.StartsWith(systemRootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            value = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                value.Substring(systemRootPrefix.Length));
        }

        if (value.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            value = value.Substring(4);
        }

        if (!Path.IsPathRooted(value)) return null;

        try { return Path.GetFullPath(value); }
        catch { return null; }
    }

    public static bool IsDirectChildOfDirectory(string? filePath, string? directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directory)) return false;

            string full = Path.GetFullPath(filePath);
            string dir = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!full.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return false;

            string relative = full.Substring(dir.Length);
            return relative.Length > 0 &&
                   relative.IndexOf(Path.DirectorySeparatorChar) < 0 &&
                   relative.IndexOf(Path.AltDirectorySeparatorChar) < 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsTrustedImage(string? imagePath, string? clientSid)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(imagePath)) return false;
            if (!File.Exists(imagePath)) return false;
            if ((File.GetAttributes(imagePath) & FileAttributes.ReparsePoint) != 0) return false;

            if (AuthenticodeVerifier.VerifyFileAuthenticode(imagePath)) return true;

            // A signature that is present but invalid (tampered, wrong publisher, expired) is never
            // downgraded to the unsigned path. Any uncertainty about the PE signature table fails closed.
            if (!TryHasEmbeddedSignature(imagePath, out bool hasEmbeddedSignature)) return false;
            if (hasEmbeddedSignature) return false;

            string? directory = Path.GetDirectoryName(imagePath);
            return directory != null && IsDirectoryProtectedFromSid(directory, clientSid);
        }
        catch
        {
            return false;
        }
    }

    public static bool HasEmbeddedSignature(string imagePath) =>
        TryHasEmbeddedSignature(imagePath, out bool hasSignature) && hasSignature;

    private static bool TryHasEmbeddedSignature(string imagePath, out bool hasSignature)
    {
        hasSignature = false;
        try
        {
            using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < 0x40) return false;
            using var reader = new BinaryReader(fs);
            if (reader.ReadUInt16() != 0x5A4D) return false; // MZ
            fs.Position = 0x3C;
            int peOffset = reader.ReadInt32();
            if (peOffset <= 0 || peOffset + 24 > fs.Length) return false;
            fs.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550) return false; // PE\0\0
            fs.Position = peOffset + 20;
            ushort optionalHeaderSize = reader.ReadUInt16();
            if (optionalHeaderSize < 128 || peOffset + 24L + optionalHeaderSize > fs.Length) return false;
            fs.Position = peOffset + 24;
            ushort magic = reader.ReadUInt16();
            long dataDirOffset;
            if (magic == 0x10B) dataDirOffset = peOffset + 24 + 96;      // PE32
            else if (magic == 0x20B) dataDirOffset = peOffset + 24 + 112; // PE32+
            else return false;
            long securityDirOffset = dataDirOffset + 4 * 8; // IMAGE_DIRECTORY_ENTRY_SECURITY
            if (securityDirOffset + 8 > peOffset + 24L + optionalHeaderSize) return false;
            fs.Position = securityDirOffset;
            uint certificateTableOffset = reader.ReadUInt32();
            uint certificateTableSize = reader.ReadUInt32();
            if (certificateTableOffset == 0 || certificateTableSize == 0) return true;
            if ((long)certificateTableOffset + certificateTableSize > fs.Length) return false;
            hasSignature = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsDirectoryProtectedFromSid(string? directory, string? clientSid)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;

            var di = new DirectoryInfo(directory);
            if (!di.Exists) return false;
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return false;

            var sec = di.GetAccessControl(AccessControlSections.Access);
            SecurityIdentifier? clientIdentity = null;
            if (!string.IsNullOrEmpty(clientSid))
            {
                clientIdentity = new SecurityIdentifier(clientSid);
            }

            foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow) continue;
                if (!HasWriteRights(rule.FileSystemRights)) continue;
                if (rule.IdentityReference is not SecurityIdentifier sid) continue;

                if (clientIdentity != null && sid.Equals(clientIdentity)) return false;

                if (sid.IsWellKnown(WellKnownSidType.WorldSid) ||
                    sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
                    sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid) ||
                    sid.IsWellKnown(WellKnownSidType.BuiltinGuestsSid) ||
                    sid.IsWellKnown(WellKnownSidType.NetworkSid) ||
                    sid.IsWellKnown(WellKnownSidType.AnonymousSid))
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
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
