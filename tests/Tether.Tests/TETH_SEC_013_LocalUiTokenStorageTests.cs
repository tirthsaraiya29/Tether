using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;
using Tether.CommunicationService.FileTransfer;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_013_LocalUiTokenStorageTests
{
    private static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tether_token_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    private static TokenStore CreateTestStore(string dir) =>
        new TokenStore(dir, null, FallbackCredentialTestProtector.Wrap, FallbackCredentialTestProtector.Unwrap);

    [Fact]
    public void TokenFile_IsCreatedWithRestrictiveOwnedAcl()
    {
        string dir = NewDir();
        try
        {
            var store = CreateTestStore(dir);
            string token = store.GetOrCreateLocalUiToken();
            string file = Path.Combine(dir, "local_ui_token.dat");

            Assert.True(File.Exists(file));
            Assert.True(TokenStore.VerifyFileAcl(file), "final token file must retain a restrictive descriptor");

            var sec = new FileInfo(file).GetAccessControl(AccessControlSections.Access);
            Assert.True(sec.AreAccessRulesProtected, "inheritance must be disabled");

            var broadWrite = sec.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(r => r.AccessControlType == AccessControlType.Allow)
                .Where(r => HasWrite(r.FileSystemRights))
                .Where(r => r.IdentityReference is SecurityIdentifier sid &&
                            (sid.IsWellKnown(WellKnownSidType.WorldSid) ||
                             sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
                             sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid) ||
                             sid.IsWellKnown(WellKnownSidType.NetworkSid)))
                .ToList();
            Assert.Empty(broadWrite);

            Assert.DoesNotContain(token, System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void TokenDirectory_IsRestrictedBeforeSecretExists()
    {
        string dir = NewDir();
        try
        {
            var store = CreateTestStore(dir);
            store.GetOrCreateLocalUiToken();

            var dirSec = new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access);
            Assert.True(dirSec.AreAccessRulesProtected);

            bool broadWrite = dirSec.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(r => r.AccessControlType == AccessControlType.Allow &&
                          HasWrite(r.FileSystemRights) &&
                          r.IdentityReference is SecurityIdentifier sid &&
                          (sid.IsWellKnown(WellKnownSidType.WorldSid) ||
                           sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
                           sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid) ||
                           sid.IsWellKnown(WellKnownSidType.NetworkSid)));
            Assert.False(broadWrite);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void TokenDirectoryAcl_IsReadBackVerifiedAndRejectsBroadWrite()
    {
        string dir = NewDir();
        try
        {
            // A newly-created directory inherits its parent ACL and must not pass until secured.
            Assert.False(TokenStore.VerifyDirectoryAcl(dir));

            TokenStore.EnsureDirectoryAclOrThrow(dir);
            Assert.True(TokenStore.VerifyDirectoryAcl(dir));

            var sec = new DirectoryInfo(dir).GetAccessControl();
            sec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                FileSystemRights.Modify,
                AccessControlType.Allow));
            new DirectoryInfo(dir).SetAccessControl(sec);

            Assert.False(TokenStore.VerifyDirectoryAcl(dir),
                "broadly writable token directories must fail verification");
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void TemporaryFileSecurity_DoesNotGrantBroadWriteAccess()
    {
        var sec = TokenStore.CreateLocalTokenFileSecurity();
        Assert.True(sec.AreAccessRulesProtected);

        bool broadWrite = sec.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Allow &&
                      HasWrite(r.FileSystemRights) &&
                      r.IdentityReference is SecurityIdentifier sid &&
                      (sid.IsWellKnown(WellKnownSidType.WorldSid) ||
                       sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) ||
                       sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid)));
        Assert.False(broadWrite);

        var consoleUserSid = TokenStore.GetActiveConsoleUserSid();
        var currentUserSid = WindowsIdentity.GetCurrent().User;
        if (consoleUserSid != null && (currentUserSid == null || !consoleUserSid.Equals(currentUserSid)))
        {
            bool hasConsoleUserAce = sec.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(r => r.AccessControlType == AccessControlType.Allow &&
                          r.IdentityReference is SecurityIdentifier sid &&
                          sid.Equals(consoleUserSid));
            Assert.False(hasConsoleUserAce, "local_ui_token.dat must not grant read access to the active console user");
        }
    }

    [Fact]
    public void AclVerification_RejectsInheritedOrBroadlyWritableFiles()
    {
        string dir = NewDir();
        try
        {
            string file = Path.Combine(dir, "insecure.dat");
            File.WriteAllText(file, "secret");
            Assert.False(TokenStore.VerifyFileAcl(file), "an inherited, unrestricted file must fail verification");

            Assert.True(TokenStore.EnsureFileAcl(file));
            Assert.True(TokenStore.VerifyFileAcl(file));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void Persistence_LeavesNoTemporaryFilesBehind()
    {
        string dir = NewDir();
        try
        {
            CreateTestStore(dir).GetOrCreateLocalUiToken();
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            Assert.Empty(Directory.GetFiles(dir, ".*.tmp"));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void CorruptCiphertext_IsRejectedAndReplaced()
    {
        string dir = NewDir();
        try
        {
            var store = CreateTestStore(dir);
            string first = store.GetOrCreateLocalUiToken();
            string file = Path.Combine(dir, "local_ui_token.dat");

            File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4, 5 });

            Assert.False(LocalUiTokenFile.TryReadTokenForTesting(file, out _, FallbackCredentialTestProtector.Unwrap));

            var restarted = CreateTestStore(dir);
            string replacement = restarted.GetOrCreateLocalUiToken();
            Assert.NotEqual(first, replacement);
            Assert.True(restarted.ValidateToken(replacement, "LOCAL_UI"));
            Assert.True(LocalUiTokenFile.TryReadTokenForTesting(file, out var record, FallbackCredentialTestProtector.Unwrap));
            Assert.Equal(replacement, record!.Token);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void ExpiredPersistedToken_IsReplaced()
    {
        string dir = NewDir();
        try
        {
            var expired = new LocalUiTokenRecord(new string('a', 64), DateTimeOffset.UtcNow.AddMinutes(-1));
            string file = Path.Combine(dir, "local_ui_token.dat");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(file, LocalUiTokenFile.ProtectForTesting(JsonSerializer.SerializeToUtf8Bytes(expired), FallbackCredentialTestProtector.Wrap));

            var store = CreateTestStore(dir);
            string token = store.GetOrCreateLocalUiToken();
            Assert.NotEqual(expired.Token, token);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void TokenSurvivesServiceRestartAndIsReused()
    {
        string dir = NewDir();
        try
        {
            string first = CreateTestStore(dir).GetOrCreateLocalUiToken();
            string second = CreateTestStore(dir).GetOrCreateLocalUiToken();
            Assert.Equal(first, second);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void Revocation_RemovesPersistedTokenAndInvalidatesMemory()
    {
        string dir = NewDir();
        try
        {
            var store = CreateTestStore(dir);
            string token = store.GetOrCreateLocalUiToken();
            string file = Path.Combine(dir, "local_ui_token.dat");
            Assert.True(File.Exists(file));

            store.RevokeLocalUiToken();

            Assert.False(store.ValidateToken(token, "LOCAL_UI"));
            Assert.False(File.Exists(file));
            Assert.False(LocalUiTokenFile.TryReadTokenForTesting(file, out _, FallbackCredentialTestProtector.Unwrap));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void Rotation_ReplacesTokenAndInvalidatesOldOne()
    {
        string dir = NewDir();
        try
        {
            var store = CreateTestStore(dir);
            string oldToken = store.GetOrCreateLocalUiToken();
            string newToken = store.RotateLocalUiToken();

            Assert.NotEqual(oldToken, newToken);
            Assert.False(store.ValidateToken(oldToken, "LOCAL_UI"));
            Assert.True(store.ValidateToken(newToken, "LOCAL_UI", "FILES"));

            Assert.True(LocalUiTokenFile.TryReadTokenForTesting(Path.Combine(dir, "local_ui_token.dat"), out var record, FallbackCredentialTestProtector.Unwrap));
            Assert.Equal(newToken, record!.Token);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void ConcurrentCreationWithinOneStore_YieldsOneToken()
    {
        string dir = NewDir();
        try
        {
            var store = CreateTestStore(dir);
            var tokens = new string[32];
            Parallel.For(0, tokens.Length, i => tokens[i] = store.GetOrCreateLocalUiToken());

            Assert.Single(tokens.Distinct(StringComparer.Ordinal));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public void AtomicReplacementFailure_DoesNotCorruptExistingToken()
    {
        string dir = NewDir();
        try
        {
            var store = CreateTestStore(dir);
            string original = store.GetOrCreateLocalUiToken();
            string file = Path.Combine(dir, "local_ui_token.dat");

            // Hold the destination open so the atomic replace cannot complete.
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.ThrowsAny<Exception>(() => store.RotateLocalUiToken());
            }

            Assert.True(LocalUiTokenFile.TryReadTokenForTesting(file, out var record, FallbackCredentialTestProtector.Unwrap));
            Assert.Equal(original, record!.Token);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally { Cleanup(dir); }
    }

    private static bool HasWrite(FileSystemRights rights)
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
