namespace Tether.LinuxDaemon.Config;

/// <summary>
/// Compile-time security and storage profile separation between development and production builds.
/// Production builds never define TETHER_DEV_BUILD and cannot enable development bypasses at runtime.
/// </summary>
public static class BuildProfile
{
#if TETHER_DEV_BUILD
    public const bool IsDevelopmentBuild = true;
    public const string Name = "development";
    public const string DisplayLabel = "Development (TETHER_DEV_BUILD)";
    public const string DefaultSystemConfigPath = "/etc/tether/tether.dev.conf";
    public const string DefaultSystemDataDir = "/var/lib/tether-dev";
    public const string DefaultSystemLogDir = "/var/log/tether-dev";
    public const string DefaultSystemRunDir = "/run/tether-dev";
    public const string TrustStoreFileName = "trust.dev.json";
    public const string TrustKeyFileName = "trust.dev.key";
#else
    public const bool IsDevelopmentBuild = false;
    public const string Name = "production";
    public const string DisplayLabel = "Production";
    public const string DefaultSystemConfigPath = "/etc/tether/tether.conf";
    public const string DefaultSystemDataDir = "/var/lib/tether";
    public const string DefaultSystemLogDir = "/var/log/tether";
    public const string DefaultSystemRunDir = "/run/tether";
    public const string TrustStoreFileName = "trust.json";
    public const string TrustKeyFileName = "trust.key";
#endif
}
