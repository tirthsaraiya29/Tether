using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading.Tasks;
using System.Security.AccessControl;
using System.Security.Principal;
using Tether.CommunicationService;
using Tether.CommunicationService.FileTransfer;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

/// <summary>
/// Unit-level coverage for the service pipe ACL and process-image trust policy. A full
/// end-to-end pipe test additionally requires an installed Windows service running as SYSTEM
/// (with its registered ImagePath) and a DesktopUI process in the console session; those
/// prerequisites are not available in a headless test host.
/// </summary>
public class TETH_SEC_014_PipeIdentityAndAclTests
{
    private static byte[] CreateUnsignedPeImage()
    {
        const int peOffset = 0x80;
        const ushort optionalHeaderSize = 0xF0;
        byte[] image = new byte[peOffset + 24 + optionalHeaderSize];
        image[0] = (byte)'M';
        image[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x3C), peOffset);
        image[peOffset] = (byte)'P';
        image[peOffset + 1] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(peOffset + 20), optionalHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(peOffset + 24), 0x20B); // PE32+
        // All data directories, including IMAGE_DIRECTORY_ENTRY_SECURITY, remain zeroed.
        return image;
    }

    private static SecurityIdentifier? ClientSid()
    {
        try { return TokenStore.GetActiveConsoleUserSid() ?? WindowsIdentity.GetCurrent().User; }
        catch { return WindowsIdentity.GetCurrent().User; }
    }

    [Fact]
    public void ServicePipeAcl_DoesNotGrantClientsInstanceCreation()
    {
        var security = PipeServer.CreatePipeSecurity();
        var clientSid = ClientSid();

        foreach (var rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                     .Cast<PipeAccessRule>()
                     .Where(r => r.AccessControlType == AccessControlType.Allow))
        {
            if (rule.IdentityReference is not SecurityIdentifier sid) continue;
            if (clientSid != null && sid.Equals(clientSid))
            {
                Assert.False((rule.PipeAccessRights & PipeAccessRights.CreateNewInstance) != 0,
                    "the interactive user must not be able to create pipe instances");
            }

            if (sid.IsWellKnown(WellKnownSidType.WorldSid) ||
                sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid))
            {
                Assert.Fail($"broad principal {sid} must not be granted pipe access");
            }
        }
    }

    [Fact]
    public void ServicePipeAcl_ServerPrincipalsKeepControl()
    {
        var security = PipeServer.CreatePipeSecurity();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();

        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Allow &&
                                    r.IdentityReference.Equals(systemSid) &&
                                    (r.PipeAccessRights & PipeAccessRights.CreateNewInstance) != 0);
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Allow &&
                                    r.IdentityReference.Equals(adminSid));
    }

    [Fact]
    public void ServicePipeAcl_RejectsNetworkAndAnonymousCallers()
    {
        var security = PipeServer.CreatePipeSecurity();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();

        var networkSid = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        var anonymousSid = new SecurityIdentifier(WellKnownSidType.AnonymousSid, null);

        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(networkSid));
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(anonymousSid));
    }

    [Fact]
    public void DirectChildPath_MustBeInTheInstallDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), "TetherInstall");
        string expected = Path.Combine(root, "Tether.DesktopUI.exe");

        Assert.True(ProcessImageTrust.IsDirectChildOfDirectory(expected, root));
        Assert.False(ProcessImageTrust.IsDirectChildOfDirectory(Path.Combine(root, "sub", "Tether.DesktopUI.exe"), root));
        Assert.False(ProcessImageTrust.IsDirectChildOfDirectory(Path.Combine(Path.GetTempPath(), "Tether.DesktopUI.exe"), root));
        Assert.False(ProcessImageTrust.IsDirectChildOfDirectory("", root));
        Assert.False(ProcessImageTrust.IsDirectChildOfDirectory(expected, ""));
    }

    [Fact]
    public void ImageTrust_RejectsMissingOrReparseTargets()
    {
        Assert.False(ProcessImageTrust.IsTrustedImage(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".exe"), null));
        Assert.False(ProcessImageTrust.IsTrustedImage(null, null));
    }

    [Fact]
    public void ImageTrust_UnsignedBuildRequiresAProtectedDirectory()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "tether_img_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDir);
        try
        {
            string image = Path.Combine(baseDir, "Tether.DesktopUI.exe");
            byte[] peImage = CreateUnsignedPeImage();
            File.WriteAllBytes(image, peImage);
            string corruptImage = Path.Combine(baseDir, "Tether.Corrupt.exe");
            File.WriteAllBytes(corruptImage, peImage.AsSpan(0, 32).ToArray());

            // Inherited, user-writable temp directory: an unsigned image cannot be trusted.
            Assert.False(ProcessImageTrust.IsTrustedImage(image, WindowsIdentity.GetCurrent().User!.Value));

            var di = new DirectoryInfo(baseDir);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!,
                FileSystemRights.FullControl, AccessControlType.Allow));
            di.SetAccessControl(sec);

            // No broad principal can write, and the caller is not that SID: trusted as portable.
            string callerSid = new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null).Value;
            bool trustedPortable = ProcessImageTrust.IsTrustedImage(image, callerSid);
            var tryMethod = typeof(ProcessImageTrust).GetMethod(
                "TryHasEmbeddedSignature",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            object?[] tryArgs = { image, false };
            bool tryResult = (bool)tryMethod.Invoke(null, tryArgs)!;
            string peDiag;
            try
            {
                using var fs = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var br = new BinaryReader(fs);
                ushort mz = br.ReadUInt16();
                fs.Position = 0x3C;
                int po = br.ReadInt32();
                fs.Position = po;
                uint sig = br.ReadUInt32();
                fs.Position = po + 20;
                ushort ohs = br.ReadUInt16();
                fs.Position = po + 24;
                ushort magic = br.ReadUInt16();
                peDiag = $"mz={mz:X4} po={po} sig={sig:X8} ohs={ohs} magic={magic:X4} len={fs.Length}";
            }
            catch (Exception ex)
            {
                peDiag = $"{ex.GetType().Name}: {ex.Message}";
            }
            Assert.True(trustedPortable,
                $"trusted={trustedPortable} dirProtected={ProcessImageTrust.IsDirectoryProtectedFromSid(baseDir, callerSid)} " +
                $"dirProtectedNoSid={ProcessImageTrust.IsDirectoryProtectedFromSid(baseDir, null)} " +
                $"hasEmbedded={ProcessImageTrust.HasEmbeddedSignature(image)} tryResult={tryResult} hasSig={tryArgs[1]} " +
                $"authenticode={AuthenticodeVerifier.VerifyFileAuthenticode(image)} " +
                $"imageBytes={new FileInfo(image).Length} {peDiag}");

            // Truncated/corrupt PE files still fail closed even in a protected directory.
            Assert.False(ProcessImageTrust.IsTrustedImage(corruptImage, callerSid));

            // If the caller itself can write to the directory, the image must not be trusted.
            Assert.False(ProcessImageTrust.IsTrustedImage(image, WindowsIdentity.GetCurrent().User!.Value));
        }
        finally
        {
            try { Directory.Delete(baseDir, true); } catch { }
        }
    }

    [Fact]
    public async Task PipeServerIdentity_IsBoundToTheActualConnectedProcess()
    {
        string name = "TetherIdentityTest_" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(
            name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(
            ".", name, PipeDirection.InOut, PipeOptions.Asynchronous);

        Task accept = server.WaitForConnectionAsync();
        await client.ConnectAsync(5000);
        await accept;

        IntPtr handle = client.SafePipeHandle.DangerousGetHandle();
        Assert.True(ProcessImageTrust.TryGetConnectedPipeServerIdentity(
            handle, out uint pid, out string imagePath, out _));
        Assert.Equal(Environment.ProcessId, (int)pid);
        Assert.Equal(Path.GetFullPath(Environment.ProcessPath!),
            imagePath, ignoreCase: true);

        string currentSid = WindowsIdentity.GetCurrent().User!.Value;

        // The test host is unsigned and lives in a user-writable directory: not a trusted image.
        Assert.False(ProcessImageTrust.IsConnectedPipeServerTrusted(
            handle, Environment.ProcessPath!, currentSid, requireSessionZero: false));

        // A different image path is rejected even though the pipe owner resolved successfully.
        Assert.False(ProcessImageTrust.IsConnectedPipeServerTrusted(
            handle, Path.Combine(Path.GetTempPath(), "Tether.CommunicationService.exe"),
            currentSid, requireSessionZero: false));
    }

    [Fact]
    public void ServiceImagePathResolution_HandlesRegistryForms()
    {
        string expected = Path.GetFullPath(@"C:\Program Files\Tether\Tether.CommunicationService.exe");

        Assert.Equal(expected, ProcessImageTrust.ResolveExecutablePath(
            "\"C:\\Program Files\\Tether\\Tether.CommunicationService.exe\" --service"));
        Assert.Equal(expected, ProcessImageTrust.ResolveExecutablePath(
            @"C:\Program Files\Tether\Tether.CommunicationService.exe --service"));

        string systemRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"System32\TetherService.exe");
        Assert.Equal(Path.GetFullPath(systemRoot),
            ProcessImageTrust.ResolveExecutablePath(@"\SystemRoot\System32\TetherService.exe"));

        Assert.Equal(expected, ProcessImageTrust.ResolveExecutablePath(
            @"\??\C:\Program Files\Tether\Tether.CommunicationService.exe"));

        Assert.Null(ProcessImageTrust.ResolveExecutablePath("relative\\path.exe"));
        Assert.Null(ProcessImageTrust.ResolveExecutablePath(""));
        Assert.Null(ProcessImageTrust.ResolveExecutablePath(null));
    }
}
