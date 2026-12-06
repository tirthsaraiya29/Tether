using System;
using System.Collections.Generic;
using System.Linq;

namespace Tether.Shared.Security;

/// <summary>
/// Canonical, versioned capability vocabulary and authorization helpers shared
/// across Tether hosts. Capabilities are explicit, non-inheriting grants:
/// wildcards and cross-OS aliases (such as WINDOWS_ADMIN on Linux) are rejected.
/// </summary>
public static class TetherCapabilities
{
    public const int ModelVersion = 2;

    // Safe capabilities (non-destructive; granted by default after secure pairing)
    public const string Media = "MEDIA";
    public const string Notifications = "NOTIFICATIONS";
    public const string Lock = "LOCK";

    // Sensitive capabilities (require explicit user consent on Linux)
    public const string Files = "FILES";
    public const string Input = "INPUT";
    public const string Terminal = "TERMINAL";
    public const string AppLaunch = "APP_LAUNCH";
    public const string AppManagement = "APP_MANAGEMENT";
    public const string PowerElevated = "POWER_ELEVATED";
    public const string LinuxAdmin = "LINUX_ADMIN";

    // Windows-only capability (recognized in cross-platform vocabulary, never valid on Linux)
    public const string WindowsAdmin = "WINDOWS_ADMIN";

    public static readonly IReadOnlyList<string> LinuxSafe = new[]
    {
        Media,
        Notifications,
        Lock
    };

    public static readonly IReadOnlyList<string> LinuxSensitive = new[]
    {
        Files,
        Input,
        Terminal,
        AppLaunch,
        AppManagement,
        PowerElevated,
        LinuxAdmin
    };

    public static readonly IReadOnlyList<string> LinuxSupported = LinuxSafe
        .Concat(LinuxSensitive)
        .ToArray();

    private static readonly HashSet<string> LinuxSafeSet = new(LinuxSafe, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LinuxSensitiveSet = new(LinuxSensitive, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LinuxSupportedSet = new(LinuxSupported, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> AllCanonicalSet = new(
        LinuxSupported.Concat(new[] { WindowsAdmin }),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsKnownCanonical(string? capability) =>
        !string.IsNullOrWhiteSpace(capability) &&
        AllCanonicalSet.Contains(capability.Trim());

    public static bool IsLinuxSupported(string? capability) =>
        !string.IsNullOrWhiteSpace(capability) &&
        LinuxSupportedSet.Contains(capability.Trim());

    public static bool IsLinuxSafe(string? capability) =>
        !string.IsNullOrWhiteSpace(capability) &&
        LinuxSafeSet.Contains(capability.Trim());

    public static bool IsLinuxSensitive(string? capability) =>
        !string.IsNullOrWhiteSpace(capability) &&
        LinuxSensitiveSet.Contains(capability.Trim());

    public static string FormatLinuxSupported() => string.Join(",", LinuxSupported);

    public static string FormatCapabilities(IEnumerable<string>? capabilities)
    {
        if (capabilities == null) return string.Empty;
        return string.Join(",",
            capabilities
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<string> ParseLinuxCapabilities(
        string? rawCapabilities,
        out IReadOnlyList<string> rejectedCapabilities)
    {
        if (string.IsNullOrWhiteSpace(rawCapabilities))
        {
            rejectedCapabilities = Array.Empty<string>();
            return Array.Empty<string>();
        }

        var accepted = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rejected = new List<string>();

        foreach (string token in rawCapabilities.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token == "*" || !LinuxSupportedSet.Contains(token))
            {
                rejected.Add(token);
                continue;
            }

            string canonical = token.ToUpperInvariant();
            if (seen.Add(canonical))
                accepted.Add(canonical);
        }

        rejectedCapabilities = rejected;
        return accepted;
    }

    public static IReadOnlyList<string> ParseLinuxRequestedSensitive(string? rawCapabilities)
    {
        if (string.IsNullOrWhiteSpace(rawCapabilities)) return Array.Empty<string>();

        return rawCapabilities
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => LinuxSensitiveSet.Contains(token))
            .Select(token => token.ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static IReadOnlyList<string> ResolveLinuxGranted(
        IEnumerable<string> requestedSensitive,
        IEnumerable<string> approvedSensitive)
    {
        var requested = new HashSet<string>(
            requestedSensitive.Where(IsLinuxSensitive).Select(c => c.ToUpperInvariant()),
            StringComparer.OrdinalIgnoreCase);

        var approved = approvedSensitive
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToUpperInvariant())
            .Where(c => requested.Contains(c) && LinuxSensitiveSet.Contains(c));

        return LinuxSafe
            .Concat(approved)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool HasExactCapability(IEnumerable<string>? grantedCapabilities, string requiredCapability)
    {
        if (grantedCapabilities == null || string.IsNullOrWhiteSpace(requiredCapability))
            return false;

        string required = requiredCapability.Trim();
        if (required == "*" || !IsLinuxSupported(required))
            return false;

        foreach (string cap in grantedCapabilities)
        {
            if (string.Equals(cap?.Trim(), required, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
