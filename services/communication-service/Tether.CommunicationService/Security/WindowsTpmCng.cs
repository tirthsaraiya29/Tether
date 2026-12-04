using System.Runtime.Versioning;

namespace Tether.CommunicationService.Security;

/// <summary>Compatibility facade for the shared TPM-backed CNG implementation.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsTpmCng
{
    public static byte[] WrapSecret(byte[] plaintext, bool machineKey = true) => Tether.Shared.Security.WindowsTpmCng.WrapSecret(plaintext, machineKey);
    public static byte[] UnwrapSecret(byte[] blob, bool machineKey = true) => Tether.Shared.Security.WindowsTpmCng.UnwrapSecret(blob, machineKey);
    public static byte[] WrapCredential(byte[] plaintext) => Tether.Shared.Security.WindowsTpmCng.WrapCredential(plaintext);
    public static byte[] UnwrapCredential(byte[] blob) => Tether.Shared.Security.WindowsTpmCng.UnwrapCredential(blob);
    public static byte[] WrapPqcIdentitySeed(byte[] seed) => Tether.Shared.Security.WindowsTpmCng.WrapPqcIdentitySeed(seed);
    public static byte[] UnwrapPqcIdentitySeed(byte[] blob) => Tether.Shared.Security.WindowsTpmCng.UnwrapPqcIdentitySeed(blob);
    public static byte[] WrapFallbackAuth(byte[] payload) => Tether.Shared.Security.WindowsTpmCng.WrapFallbackAuth(payload);
    public static byte[] UnwrapFallbackAuth(byte[] blob) => Tether.Shared.Security.WindowsTpmCng.UnwrapFallbackAuth(blob);
    public static byte[] WrapPanicIntegrityKey(byte[] key) => Tether.Shared.Security.WindowsTpmCng.WrapPanicIntegrityKey(key);
    public static byte[] UnwrapPanicIntegrityKey(byte[] blob) => Tether.Shared.Security.WindowsTpmCng.UnwrapPanicIntegrityKey(blob);
    public static byte[] WrapLocalUiToken(byte[] token) => Tether.Shared.Security.WindowsTpmCng.WrapLocalUiToken(token);
    public static byte[] UnwrapLocalUiToken(byte[] blob) => Tether.Shared.Security.WindowsTpmCng.UnwrapLocalUiToken(blob);
    public static bool IsTpmWrapped(byte[]? blob) => Tether.Shared.Security.WindowsTpmCng.IsTpmWrapped(blob);
}
