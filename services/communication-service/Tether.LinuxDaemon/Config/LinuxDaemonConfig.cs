using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tether.LinuxDaemon.Common;
using Tether.Shared.Network;

namespace Tether.LinuxDaemon.Config;

public sealed class LinuxDaemonConfig
{
    public const string DefaultSystemConfigPath = BuildProfile.DefaultSystemConfigPath;
    public const string DefaultSystemDataDir = BuildProfile.DefaultSystemDataDir;
    public const string DefaultSystemLogDir = BuildProfile.DefaultSystemLogDir;
    public const string DefaultSystemRunDir = BuildProfile.DefaultSystemRunDir;

    [JsonPropertyName("controlPort")]
    public int ControlPort { get; set; } = NetworkConstants.ControlPort;

    [JsonPropertyName("discoveryPort")]
    public int DiscoveryPort { get; set; } = NetworkConstants.DiscoveryPort;

    [JsonPropertyName("fileTransferPort")]
    public int FileTransferPort { get; set; } = NetworkConstants.FileTransferPort;

    [JsonPropertyName("dataDir")]
    public string DataDir { get; set; } = DefaultSystemDataDir;

    [JsonPropertyName("runDir")]
    public string RunDir { get; set; } = DefaultSystemRunDir;

    [JsonPropertyName("logDir")]
    public string LogDir { get; set; } = DefaultSystemLogDir;

    [JsonPropertyName("pamSocketPath")]
    public string PamSocketPath { get; set; } = Path.Combine(DefaultSystemRunDir, "auth.sock");

    [JsonPropertyName("allowPairing")]
    public bool AllowPairing { get; set; } = true;

    [JsonPropertyName("requireBiometrics")]
    public bool RequireBiometrics { get; set; } = true;

    [JsonPropertyName("autoStartSessionHelper")]
    public bool AutoStartSessionHelper { get; set; } = true;

    /// <summary>
    /// Explicit opt-in for development pairing/attestation policy.
    /// Honored ONLY when compiled with TETHER_DEV_BUILD; ignored in production builds.
    /// </summary>
    [JsonPropertyName("allowDevelopmentPairing")]
    public bool AllowDevelopmentPairing { get; set; } = false;

    [JsonIgnore]
    public bool IsDevelopmentPairingEnabled => BuildProfile.IsDevelopmentBuild && AllowDevelopmentPairing;

    // Test-only opt-in. JsonIgnore prevents production configuration files from enabling
    // software sealing; production services always require TPM 2.0.
    [JsonIgnore]
    public bool AllowSoftwareSealingForTests { get; set; } = false;

    public static LinuxDaemonConfig Load(string? customPath = null)
    {
        string userConfigName = BuildProfile.IsDevelopmentBuild ? "tether.dev.conf" : "tether.conf";
        string path = customPath ?? (File.Exists(DefaultSystemConfigPath)
            ? DefaultSystemConfigPath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "tether", userConfigName));

        if (File.Exists(path))
        {
            try
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<LinuxDaemonConfig>(json);
                if (loaded == null)
                    throw new InvalidDataException("Tether configuration file deserialized to null.");
                return loaded;
            }
            catch (Exception ex)
            {
                // Fail closed instead of silently reverting to AllowPairing=true defaults.
                Console.Error.WriteLine($"Tether configuration file '{path}' is invalid: {ex.Message}");
                throw new InvalidDataException($"Invalid Tether configuration file '{path}'.", ex);
            }
        }

        // Return default configuration, adapted if running unprivileged as standard user
        var cfg = new LinuxDaemonConfig();
        if (!PlatformDetection.IsRoot && !File.Exists(DefaultSystemConfigPath))
        {
            string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string profileSuffix = BuildProfile.IsDevelopmentBuild ? "tether-dev" : "tether";
            cfg.DataDir = Path.Combine(userHome, ".local", "share", profileSuffix);
            cfg.RunDir = Path.Combine(userHome, ".local", "run", profileSuffix);
            cfg.LogDir = Path.Combine(userHome, ".local", "state", profileSuffix);
            cfg.PamSocketPath = File.Exists("/run/tether/auth.sock") ? "/run/tether/auth.sock" : Path.Combine(cfg.RunDir, "auth.sock");
        }

        return cfg;
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(RunDir);
        Directory.CreateDirectory(LogDir);

        if (OperatingSystem.IsLinux())
        {
            try
            {
                File.SetUnixFileMode(DataDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(LogDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(RunDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                             UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                             UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch { }
        }
    }
}
