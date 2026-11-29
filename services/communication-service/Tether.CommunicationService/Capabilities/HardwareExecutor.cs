<<<<<<< HEAD
=======
﻿using System.Security.Principal;
using System.Security.AccessControl;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Tether.CommunicationService.Power;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Capabilities;

public static class HardwareExecutor
{
    private const byte VK_VOLUME_MUTE = 0xAD;
    private const byte VK_VOLUME_DOWN = 0xAE;
    private const byte VK_VOLUME_UP = 0xAF;

    private const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("ole32.dll", SetLastError = true)]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    private const uint COINIT_MULTITHREADED = 0x0;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSDisconnectSession(IntPtr hServer, uint sessionId, bool bWait);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint SessionId, out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = false)]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int ImpersonationLevel,
        int TokenType,
        out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(
        IntPtr TokenHandle,
        int TokenInformationClass,
        ref uint TokenInformation,
        uint TokenInformationLength);

    private const int TokenSessionId = 12;
    private const int TokenLinkedToken = 19;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr TokenHandle,
        int TokenInformationClass,
        IntPtr TokenInformation,
        uint TokenInformationLength,
        out uint ReturnLength);

<<<<<<< HEAD
=======
    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);

    [StructLayout(LayoutKind.Sequential)]
    private struct SID_AND_ATTRIBUTES
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_MANDATORY_LABEL
    {
        public SID_AND_ATTRIBUTES Label;
    }

    private const int TokenElevationType = 18;
    private const int TokenIntegrityLevel = 25;
    private const int TokenElevationTypeDefault = 1;
    private const int TokenElevationTypeFull = 2;
    private const int TokenElevationTypeLimited = 3;
    private const uint SecurityMandatoryMediumRid = 0x2000;

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(
        out IntPtr lpEnvironment,
        IntPtr hToken,
        bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_NO_WINDOW = 0x08000000;

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern bool CreateProcessAsUser(
        IntPtr hToken,
        string? lpApplicationName,
        string? lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
<<<<<<< HEAD
=======
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out object ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    private static readonly IntPtr WTS_CURRENT_SERVER_HANDLE = IntPtr.Zero;

    private static string SessionHelperPath =>
        Path.Combine(AppContext.BaseDirectory, "Tether.SessionHelper.exe");

    public static int GetSystemVolumeLevelInUserSession(ITetherLogger logger)
    {
        bool ok = RunHelperAsUser(new[] { "get-volume" }, logger, out int vol);
        return ok ? vol : -1;
    }

<<<<<<< HEAD
=======
    public static bool GetSystemMuteInUserSession(ITetherLogger logger)
    {
        bool ok = RunHelperAsUser(new[] { "get-mute" }, logger, out int mute);
        return ok && mute == 1;
    }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    public static int GetSystemBrightnessLevelInUserSession(ITetherLogger logger)
    {
        bool ok = RunHelperAsUser(new[] { "get-brightness" }, logger, out int bri);
        return ok ? bri : -1;
    }

    public static bool LaunchHelperDaemonInUserSession(ITetherLogger logger)
    {
        if (!File.Exists(SessionHelperPath))
        {
            logger.Warning($"HardwareExecutor: helper not found at {SessionHelperPath}");
            return false;
        }

        uint activeSession = WTSGetActiveConsoleSessionId();
        if (activeSession == 0xFFFFFFFF)
        {
            return false;
        }

        return SpawnHelperDaemonInUserSession(activeSession, logger);
    }

    public static bool ExecuteCommand(string command, ITetherLogger logger)
    {
        return ExecuteCommand(command, logger, out _);
    }

    public static bool ExecuteCommand(string command, ITetherLogger logger, out int currentVol)
    {
        currentVol = -1;
        string cmd = command.Trim().ToLowerInvariant();
        logger.Info($"HardwareExecutor: Executing hardware command '{cmd}'...");

        try
        {
            if (cmd.StartsWith("volume_set:") || cmd.StartsWith("set_volume:") || cmd.StartsWith("vol_set:"))
            {
                var parts = cmd.Split(':');
                if (parts.Length > 1 && int.TryParse(parts[1], out int targetLevel))
                {
                    int clamped = Math.Clamp(targetLevel, 0, 100);
                    bool ok = RunHelperAsUser(new[] { "set-volume", clamped.ToString() }, logger, out _);
                    if (ok) currentVol = clamped;
                    logger.Info($"HardwareExecutor: set-volume({clamped}) -> {ok}");
                    return ok;
                }
            }

            if (cmd.StartsWith("brightness_set:") || cmd.StartsWith("set_brightness:") || cmd.StartsWith("bright_set:"))
            {
                var parts = cmd.Split(':');
                if (parts.Length > 1 && int.TryParse(parts[1], out int targetLevel))
                {
                    int clamped = Math.Clamp(targetLevel, 0, 100);
                    bool ok = RunHelperAsUser(new[] { "set-brightness", clamped.ToString() }, logger, out _);
                    logger.Info($"HardwareExecutor: set-brightness({clamped}) -> {ok}");
                    return ok;
                }
            }

            switch (cmd)
            {
                case "unlock":
<<<<<<< HEAD
=======
                    if (!IsWorkstationLockedInActiveSession())
                    {
                        ResetUnlockEvent(@"Global\TetherPhoneAppUnlocked", logger);
                        logger.Info("HardwareExecutor: Workstation is already unlocked; cleared any stale unlock signal.");
                        return true;
                    }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                    return SignalUnlockEvent(@"Global\TetherPhoneAppUnlocked", logger);

                case "lock":
                case "lock_now":
<<<<<<< HEAD
=======
                case "panic":
                    ResetUnlockEvent(@"Global\TetherPhoneAppUnlocked", logger);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                    bool locked = LockWorkStation();
                    if (!locked)
                    {
                        uint activeSession = WTSGetActiveConsoleSessionId();
                        if (activeSession != 0xFFFFFFFF)
                        {
                            locked = WTSDisconnectSession(WTS_CURRENT_SERVER_HANDLE, activeSession, false);
                        }
                    }
                    logger.Info($"HardwareExecutor: LockWorkStation/Disconnect result = {locked}");
                    return locked;

                case "sleep":
                case "pwr_sleep":
                    PowerEventHub.Watcher?.RecordInitiated(
                        TetherPowerEventType.Sleep, "Tether.HardwareExecutor");
                    bool slept = SetSuspendState(false, true, false);
                    if (!slept)
                    {
                        Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0") { CreateNoWindow = true, UseShellExecute = false });
                    }
                    return true;

                case "shutdown":
                case "pwr_shutdown":
                    PowerEventHub.Watcher?.RecordInitiated(
                        TetherPowerEventType.Shutdown, "Tether.HardwareExecutor");
                    Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0 /f") { CreateNoWindow = true, UseShellExecute = false });
                    return true;

                case "reboot":
                case "pwr_reboot":
                    PowerEventHub.Watcher?.RecordInitiated(
                        TetherPowerEventType.Restart, "Tether.HardwareExecutor");
                    Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0 /f") { CreateNoWindow = true, UseShellExecute = false });
                    return true;

                case "vol_get":
                case "volume_get":
                case "get_volume":
                    bool getOk = RunHelperAsUser(new[] { "get-volume" }, logger, out currentVol);
                    if (!getOk)
                    {
                        currentVol = GetSystemVolumeLevel(logger);
                    }
                    logger.Info($"HardwareExecutor: get-volume -> {currentVol}");
                    return currentVol >= 0;

                case "vol_up":
                case "volume_up":
                    bool upOk = RunHelperAsUser(new[] { "adjust-volume", "+5" }, logger, out _);
                    if (upOk) RunHelperAsUser(new[] { "get-volume" }, logger, out currentVol);
                    logger.Info($"HardwareExecutor: adjust-volume(+5) -> {upOk}");
                    return upOk;

                case "vol_down":
                case "volume_down":
                    bool downOk = RunHelperAsUser(new[] { "adjust-volume", "-5" }, logger, out _);
                    if (downOk) RunHelperAsUser(new[] { "get-volume" }, logger, out currentVol);
                    logger.Info($"HardwareExecutor: adjust-volume(-5) -> {downOk}");
                    return downOk;

                case "volume_mute":
                case "mute":
                    bool muteOk = RunHelperAsUser(new[] { "toggle-mute" }, logger, out _);
                    if (muteOk) RunHelperAsUser(new[] { "get-volume" }, logger, out currentVol);
                    logger.Info($"HardwareExecutor: toggle-mute -> {muteOk}");
                    return muteOk;

<<<<<<< HEAD
=======
                case "volume_mute_on":
                case "mute_on":
                    bool muteOnOk = RunHelperAsUser(new[] { "set-mute", "true" }, logger, out _);
                    if (muteOnOk) RunHelperAsUser(new[] { "get-volume" }, logger, out currentVol);
                    logger.Info($"HardwareExecutor: set-mute true -> {muteOnOk}");
                    return muteOnOk;

                case "volume_mute_off":
                case "unmute":
                case "mute_off":
                    bool muteOffOk = RunHelperAsUser(new[] { "set-mute", "false" }, logger, out _);
                    if (muteOffOk) RunHelperAsUser(new[] { "get-volume" }, logger, out currentVol);
                    logger.Info($"HardwareExecutor: set-mute false -> {muteOffOk}");
                    return muteOffOk;

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                case "bright_get":
                case "brightness_get":
                case "get_brightness":
                    bool brightOk = RunHelperAsUser(new[] { "get-brightness" }, logger, out _);
                    logger.Info($"HardwareExecutor: get-brightness -> {brightOk}");
                    return brightOk;

                case "bright_up":
                case "brightness_up":
                    return RunHelperAsUser(new[] { "brightness-up", "10" }, logger, out _);

                case "bright_down":
                case "brightness_down":
                    return RunHelperAsUser(new[] { "brightness-down", "10" }, logger, out _);

                case "launch_browser":
                case "browser":
<<<<<<< HEAD
                    return LaunchInUserSession("cmd.exe /c start https://www.google.com", logger);
=======
                    return LaunchInUserSession("explorer.exe https://www.google.com", logger);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

                case "launch_task_manager":
                case "taskmgr":
                    return LaunchInUserSession("taskmgr.exe", logger);

                case "launch_explorer":
                case "explorer":
                    return LaunchInUserSession("explorer.exe", logger);

                case "launch_settings":
                case "settings":
<<<<<<< HEAD
                    return LaunchInUserSession("cmd.exe /c start ms-settings:", logger);
=======
                    return LaunchInUserSession("explorer.exe ms-settings:", logger);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

                case "launch_calc":
                case "calc":
                    return LaunchInUserSession("calc.exe", logger);

                case "launch_notepad":
                case "notepad":
                    return LaunchInUserSession("notepad.exe", logger);

                default:
                    logger.Warning($"HardwareExecutor: Unrecognized or unsupported command '{cmd}'. Execution rejected.");
                    return false;
            }
        }
        catch (Exception ex)
        {
            logger.Error($"HardwareExecutor: Failed executing '{cmd}': {ex.Message}");
            return false;
        }
    }

    public static bool RunHelperAsUser(string[] helperArgs, ITetherLogger logger, out int numericResult)
    {
        numericResult = -1;

        if (!File.Exists(SessionHelperPath))
        {
            logger.Warning($"HardwareExecutor: helper not found at {SessionHelperPath}");
            return false;
        }

        uint activeSession = WTSGetActiveConsoleSessionId();
        if (activeSession == 0xFFFFFFFF)
        {
            logger.Warning("HardwareExecutor: No active console session available.");
            return false;
        }

        var sb = new StringBuilder();
        sb.Append('"').Append(SessionHelperPath).Append('"');
        foreach (var a in helperArgs)
        {
            sb.Append(' ').Append(a);
        }
        string cmdLine = sb.ToString();

        long exitCode = SpawnHelperDirectInUserSession(cmdLine, activeSession, logger);
        if (exitCode < 0) return false;

        logger.Info($"HardwareExecutor: helper exit=0x{exitCode:X}");

        if ((uint)exitCode == 0x80008096)
        {
            logger.Error(
                "HardwareExecutor: SessionHelper failed to load the .NET runtime in the user session. " +
                "Publish Tether.SessionHelper as SelfContained=true (see Tether.SessionHelper.csproj).");
            return false;
        }

<<<<<<< HEAD
=======
        if (helperArgs.Length > 0 && string.Equals(helperArgs[0], "get-mute", StringComparison.OrdinalIgnoreCase))
        {
            if (exitCode == 0 || exitCode == 1)
            {
                numericResult = (int)exitCode;
                return true;
            }
            return false;
        }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        bool isGetVolumeOrBrightness =
            helperArgs.Length > 0 &&
            (string.Equals(helperArgs[0], "get-volume", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(helperArgs[0], "get-brightness", StringComparison.OrdinalIgnoreCase));

        if (isGetVolumeOrBrightness)
        {
            if (exitCode >= 0 && exitCode <= 100)
            {
                numericResult = (int)exitCode;
                return true;
            }
            return false;
        }

        return exitCode == 0;
    }

<<<<<<< HEAD
    private static IntPtr GetBestSessionToken(IntPtr userToken, out IntPtr linkedTokenToClose, ITetherLogger? logger = null)
    {
        linkedTokenToClose = IntPtr.Zero;
        IntPtr pLinked = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            if (GetTokenInformation(userToken, TokenLinkedToken, pLinked, (uint)IntPtr.Size, out _))
            {
                IntPtr linked = Marshal.ReadIntPtr(pLinked);
                if (linked != IntPtr.Zero)
                {
                    linkedTokenToClose = linked;
                    logger?.Info("HardwareExecutor: using elevated linked token for user session execution.");
                    return linked;
                }
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(pLinked);
        }
        return userToken;
=======
    /// <summary>
    /// Selects a non-elevated interactive-user token. If WTS returns the full UAC token,
    /// use its linked limited token. If a medium-or-lower token cannot be established,
    /// fail closed rather than launching a desktop helper with administrator integrity.
    /// </summary>
    private static bool TryGetStandardUserToken(IntPtr sessionToken, out IntPtr standardToken, out bool ownsStandardToken)
    {
        standardToken = sessionToken;
        ownsStandardToken = false;

        IntPtr elevationBuffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            if (!GetTokenInformation(sessionToken, TokenElevationType, elevationBuffer,
                    sizeof(int), out _))
                return false;

            int elevationType = Marshal.ReadInt32(elevationBuffer);
            if (elevationType == TokenElevationTypeFull)
            {
                IntPtr linkedBuffer = Marshal.AllocHGlobal(IntPtr.Size);
                try
                {
                    if (!GetTokenInformation(sessionToken, TokenLinkedToken, linkedBuffer,
                            (uint)IntPtr.Size, out _))
                        return false;

                    standardToken = Marshal.ReadIntPtr(linkedBuffer);
                    if (standardToken == IntPtr.Zero) return false;
                    ownsStandardToken = true;
                }
                finally
                {
                    Marshal.FreeHGlobal(linkedBuffer);
                }
            }
            else if (elevationType != TokenElevationTypeDefault &&
                     elevationType != TokenElevationTypeLimited)
            {
                return false;
            }

            if (IsTokenAtMostMediumIntegrity(standardToken)) return true;

            if (ownsStandardToken) CloseHandle(standardToken);
            standardToken = IntPtr.Zero;
            ownsStandardToken = false;
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(elevationBuffer);
        }
    }

    internal static bool IsIntegrityLevelAtMostMedium(uint integrityRid) => integrityRid <= SecurityMandatoryMediumRid;

    private static bool IsTokenAtMostMediumIntegrity(IntPtr token)
    {
        if (!GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out uint required) ||
            required == 0 || required > 4096)
        {
            int error = Marshal.GetLastWin32Error();
            if (error != 122 || required == 0 || required > 4096) return false;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, required, out _))
                return false;

            var label = Marshal.PtrToStructure<TOKEN_MANDATORY_LABEL>(buffer);
            if (label.Label.Sid == IntPtr.Zero) return false;

            IntPtr countPtr = GetSidSubAuthorityCount(label.Label.Sid);
            if (countPtr == IntPtr.Zero) return false;
            byte count = Marshal.ReadByte(countPtr);
            if (count == 0) return false;

            IntPtr ridPtr = GetSidSubAuthority(label.Label.Sid, (uint)(count - 1));
            if (ridPtr == IntPtr.Zero) return false;
            uint integrityRid = unchecked((uint)Marshal.ReadInt32(ridPtr));
            return IsIntegrityLevelAtMostMedium(integrityRid);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    private static bool SpawnHelperDaemonInUserSession(uint activeSession, ITetherLogger logger)
    {
        if (!WTSQueryUserToken(activeSession, out IntPtr userToken))
<<<<<<< HEAD
        {
            return false;
        }

        try
        {
            IntPtr tokenToDuplicate = GetBestSessionToken(userToken, out IntPtr linkedTokenToClose, logger);
            try
            {
                if (!DuplicateTokenEx(tokenToDuplicate, 0x10000000, IntPtr.Zero, 2, 1, out IntPtr primaryToken))
            {
=======
            return false;

        try
        {
            if (!TryGetStandardUserToken(userToken, out IntPtr standardToken, out bool ownsStandardToken))
            {
                logger.Warning("HardwareExecutor: refusing to launch SessionHelper without a verified medium-integrity user token.");
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                return false;
            }

            try
            {
<<<<<<< HEAD
                uint sid = activeSession;
                SetTokenInformation(primaryToken, TokenSessionId, ref sid, sizeof(uint));

                IntPtr envBlock = IntPtr.Zero;
                bool envCreated = CreateEnvironmentBlock(out envBlock, primaryToken, false);

                try
                {
                    var si = new STARTUPINFO
                    {
                        cb = Marshal.SizeOf<STARTUPINFO>(),
                        lpDesktop = @"WinSta0\Default"
                    };
                    var pi = new PROCESS_INFORMATION();

                    uint flags = CREATE_NO_WINDOW;
                    if (envCreated) flags |= CREATE_UNICODE_ENVIRONMENT;

                    string workingDir = Path.GetDirectoryName(SessionHelperPath) ?? AppContext.BaseDirectory;
                    string cmdLine = "\"" + SessionHelperPath + "\"";

                    bool ok = CreateProcessAsUser(
                        primaryToken,
                        SessionHelperPath,
                        cmdLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        flags,
                        envCreated ? envBlock : IntPtr.Zero,
                        workingDir,
                        ref si,
                        out pi);

                    if (ok)
                    {
                        logger.Info($"HardwareExecutor: launched helper daemon in session {activeSession} (PID {pi.dwProcessId}).");
                        CloseHandle(pi.hProcess);
                        CloseHandle(pi.hThread);
                    }
                    else
                    {
                        logger.Warning($"HardwareExecutor: daemon CreateProcessAsUser failed err={Marshal.GetLastWin32Error()}.");
                    }

                    return ok;
                }
                finally
                {
                    if (envCreated && envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                }
            }
                finally { CloseHandle(primaryToken); }
            }
            finally
            {
                if (linkedTokenToClose != IntPtr.Zero) CloseHandle(linkedTokenToClose);
            }
        }
        finally { CloseHandle(userToken); }
=======
                if (!DuplicateTokenEx(standardToken, 0x10000000, IntPtr.Zero, 2, 1, out IntPtr primaryToken))
                {
                    logger.Warning($"HardwareExecutor: DuplicateTokenEx failed err={Marshal.GetLastWin32Error()}.");
                    return false;
                }

                try
                {
                    uint sessionId = activeSession;
                    if (!SetTokenInformation(primaryToken, TokenSessionId, ref sessionId, sizeof(uint)))
                    {
                        logger.Warning($"HardwareExecutor: SetTokenInformation(TokenSessionId) failed err={Marshal.GetLastWin32Error()}.");
                        return false;
                    }

                    if (!CreateEnvironmentBlock(out IntPtr envBlock, primaryToken, false))
                    {
                        logger.Warning($"HardwareExecutor: CreateEnvironmentBlock failed err={Marshal.GetLastWin32Error()}.");
                        return false;
                    }

                    try
                    {
                        var startupInfo = new STARTUPINFO
                        {
                            cb = Marshal.SizeOf<STARTUPINFO>(),
                            lpDesktop = @"WinSta0\Default"
                        };
                        string workingDir = Path.GetDirectoryName(SessionHelperPath) ?? AppContext.BaseDirectory;
                        string commandLine = "\"" + SessionHelperPath + "\"";

                        bool started = CreateProcessAsUser(
                            primaryToken,
                            SessionHelperPath,
                            commandLine,
                            IntPtr.Zero,
                            IntPtr.Zero,
                            false,
                            CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT,
                            envBlock,
                            workingDir,
                            ref startupInfo,
                            out PROCESS_INFORMATION processInfo);

                        if (!started)
                        {
                            logger.Warning($"HardwareExecutor: SessionHelper CreateProcessAsUser failed err={Marshal.GetLastWin32Error()}.");
                            return false;
                        }

                        logger.Info($"HardwareExecutor: launched standard-token SessionHelper in session {activeSession} (PID {processInfo.dwProcessId}).");
                        CloseHandle(processInfo.hProcess);
                        CloseHandle(processInfo.hThread);
                        return true;
                    }
                    finally
                    {
                        DestroyEnvironmentBlock(envBlock);
                    }
                }
                finally
                {
                    CloseHandle(primaryToken);
                }
            }
            finally
            {
                if (ownsStandardToken) CloseHandle(standardToken);
            }
        }
        finally
        {
            CloseHandle(userToken);
        }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    private static long SpawnHelperDirectInUserSession(string cmdLine, uint activeSession, ITetherLogger logger)
    {
        if (!WTSQueryUserToken(activeSession, out IntPtr userToken))
        {
<<<<<<< HEAD
            logger.Warning($"HardwareExecutor: WTSQueryUserToken failed err={Marshal.GetLastWin32Error()}.");
=======
            int error = Marshal.GetLastWin32Error();
            if (error == 1008)
                logger.Debug($"HardwareExecutor: WTSQueryUserToken session {activeSession} has no token (workstation locked/logon screen).");
            else
                logger.Warning($"HardwareExecutor: WTSQueryUserToken failed err={error}.");
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            return -1;
        }

        try
        {
<<<<<<< HEAD
            IntPtr tokenToDuplicate = GetBestSessionToken(userToken, out IntPtr linkedTokenToClose, logger);
            try
            {
                if (!DuplicateTokenEx(tokenToDuplicate, 0x10000000, IntPtr.Zero, 2, 1, out IntPtr primaryToken))
            {
                logger.Warning($"HardwareExecutor: DuplicateTokenEx failed err={Marshal.GetLastWin32Error()}.");
=======
            if (!TryGetStandardUserToken(userToken, out IntPtr standardToken, out bool ownsStandardToken))
            {
                logger.Warning("HardwareExecutor: refusing one-shot helper without a verified medium-integrity user token.");
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                return -1;
            }

            try
            {
<<<<<<< HEAD
                uint sid = activeSession;
                SetTokenInformation(primaryToken, TokenSessionId, ref sid, sizeof(uint));

                IntPtr envBlock = IntPtr.Zero;
                bool envCreated = CreateEnvironmentBlock(out envBlock, primaryToken, false);

                try
                {
                    var si = new STARTUPINFO
                    {
                        cb = Marshal.SizeOf<STARTUPINFO>(),
                        lpDesktop = @"WinSta0\Default"
                    };
                    var pi = new PROCESS_INFORMATION();

                    uint flags = CREATE_NO_WINDOW;
                    if (envCreated) flags |= CREATE_UNICODE_ENVIRONMENT;

                    string workingDir = Path.GetDirectoryName(SessionHelperPath) ?? AppContext.BaseDirectory;

                    bool ok = CreateProcessAsUser(
                        primaryToken,
                        SessionHelperPath,
                        cmdLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        flags,
                        envCreated ? envBlock : IntPtr.Zero,
                        workingDir,
                        ref si,
                        out pi);

                    if (!ok)
                    {
                        logger.Warning($"HardwareExecutor: CreateProcessAsUser failed err={Marshal.GetLastWin32Error()} cmdLine={cmdLine}");
                        return -1;
                    }

                    uint waitResult = WaitForSingleObject(pi.hProcess, 5000);
                    uint exitCode = 0xFFFFFFFF;
                    bool haveExit = GetExitCodeProcess(pi.hProcess, out exitCode);
                    CloseHandle(pi.hProcess);
                    CloseHandle(pi.hThread);

                    if (waitResult != 0 || !haveExit)
                    {
                        logger.Warning("HardwareExecutor: Helper process timed out or failed to return exit code.");
                        return -1;
                    }

                    return exitCode;
                }
                finally
                {
                    if (envCreated && envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                }
            }
                finally { CloseHandle(primaryToken); }
            }
            finally
            {
                if (linkedTokenToClose != IntPtr.Zero) CloseHandle(linkedTokenToClose);
            }
        }
        finally { CloseHandle(userToken); }
=======
                if (!DuplicateTokenEx(standardToken, 0x10000000, IntPtr.Zero, 2, 1, out IntPtr primaryToken))
                {
                    logger.Warning($"HardwareExecutor: DuplicateTokenEx failed err={Marshal.GetLastWin32Error()}.");
                    return -1;
                }

                try
                {
                    uint sessionId = activeSession;
                    if (!SetTokenInformation(primaryToken, TokenSessionId, ref sessionId, sizeof(uint)))
                    {
                        logger.Warning($"HardwareExecutor: SetTokenInformation(TokenSessionId) failed err={Marshal.GetLastWin32Error()}.");
                        return -1;
                    }

                    if (!CreateEnvironmentBlock(out IntPtr envBlock, primaryToken, false))
                    {
                        logger.Warning($"HardwareExecutor: CreateEnvironmentBlock failed err={Marshal.GetLastWin32Error()}.");
                        return -1;
                    }

                    try
                    {
                        var startupInfo = new STARTUPINFO
                        {
                            cb = Marshal.SizeOf<STARTUPINFO>(),
                            lpDesktop = @"WinSta0\Default"
                        };
                        string workingDir = Path.GetDirectoryName(SessionHelperPath) ?? AppContext.BaseDirectory;
                        var processInfo = new PROCESS_INFORMATION();

                        bool started = CreateProcessAsUser(
                            primaryToken,
                            SessionHelperPath,
                            cmdLine,
                            IntPtr.Zero,
                            IntPtr.Zero,
                            false,
                            CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT,
                            envBlock,
                            workingDir,
                            ref startupInfo,
                            out processInfo);

                        if (!started)
                        {
                            logger.Warning($"HardwareExecutor: CreateProcessAsUser failed err={Marshal.GetLastWin32Error()} cmdLine={cmdLine}");
                            return -1;
                        }

                        try
                        {
                            uint waitResult = WaitForSingleObject(processInfo.hProcess, 5000);
                            if (waitResult != 0)
                            {
                                // Do not leave a timed-out helper running after its caller has failed.
                                TerminateProcess(processInfo.hProcess, 1);
                                WaitForSingleObject(processInfo.hProcess, 1000);
                                logger.Warning("HardwareExecutor: helper process timed out and was terminated.");
                                return -1;
                            }

                            if (!GetExitCodeProcess(processInfo.hProcess, out uint exitCode))
                            {
                                logger.Warning($"HardwareExecutor: GetExitCodeProcess failed err={Marshal.GetLastWin32Error()}.");
                                return -1;
                            }

                            return exitCode;
                        }
                        finally
                        {
                            CloseHandle(processInfo.hProcess);
                            CloseHandle(processInfo.hThread);
                        }
                    }
                    finally
                    {
                        DestroyEnvironmentBlock(envBlock);
                    }
                }
                finally
                {
                    CloseHandle(primaryToken);
                }
            }
            finally
            {
                if (ownsStandardToken) CloseHandle(standardToken);
            }
        }
        finally
        {
            CloseHandle(userToken);
        }
    }

    private static bool IsWorkstationLockedInActiveSession()
    {
        try
        {
            uint activeSession = WTSGetActiveConsoleSessionId();
            if (activeSession == 0xFFFFFFFF) return true;

            var logonProcesses = Process.GetProcessesByName("LogonUI");
            try
            {
                foreach (var p in logonProcesses)
                {
                    try
                    {
                        if ((uint)p.SessionId == activeSession) return true;
                    }
                    catch { }
                }
            }
            finally
            {
                foreach (var p in logonProcesses) { try { p.Dispose(); } catch { } }
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static void ResetUnlockEvent(string eventName = @"Global\TetherPhoneAppUnlocked", ITetherLogger? logger = null)
    {
        try
        {
            if (EventWaitHandleAcl.TryOpenExisting(eventName, System.Security.AccessControl.EventWaitHandleRights.Modify | System.Security.AccessControl.EventWaitHandleRights.ReadPermissions, out var evt))
            {
                using (evt)
                {
                    var accessControl = evt.GetAccessControl();
                    var owner = accessControl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                    if (owner != null && (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)))
                    {
                        evt.Reset();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger?.Warning($"HardwareExecutor: Failed to reset unlock event '{eventName}': {ex.Message}");
        }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    private static bool SignalUnlockEvent(string eventName, ITetherLogger logger)
    {
        try
        {
<<<<<<< HEAD
            var sec = new System.Security.AccessControl.EventWaitHandleSecurity();
            sec.SetSecurityDescriptorSddlForm("D:P(A;;GA;;;SY)(A;;GA;;;BA)");
            using var evt = EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, eventName, out bool createdNew, sec);
            bool setOk = evt.Set();
            logger.Info($"HardwareExecutor: {(createdNew ? "Created & " : "")}Signaled unlock event '{eventName}', setOk={setOk}");
            return setOk;
        }
        catch (Exception createEx)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(eventName);
                bool setOk = evt.Set();
                logger.Info($"HardwareExecutor: Opened existing & signaled unlock event '{eventName}', setOk={setOk}");
                return setOk;
            }
            catch (Exception ex)
            {
                logger.Error($"HardwareExecutor: Failed to signal unlock event '{eventName}': {createEx.Message} / {ex.Message}");
                return false;
            }
=======
            if (EventWaitHandleAcl.TryOpenExisting(eventName, EventWaitHandleRights.Modify | EventWaitHandleRights.ReadPermissions, out var existingEvt))
            {
                using (existingEvt)
                {
                    var accessControl = existingEvt.GetAccessControl();
                    var owner = accessControl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                    if (owner == null || (!owner.IsWellKnown(WellKnownSidType.LocalSystemSid) && !owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)))
                    {
                        logger.Warning($"HardwareExecutor: Untrusted owner '{owner?.Value}' on existing event '{eventName}'. Signal aborted.");
                        return false;
                    }

                    bool setOk = existingEvt.Set();
                    logger.Info($"HardwareExecutor: Signaled existing unlock event '{eventName}', setOk={setOk}");
                    return setOk;
                }
            }

            var sec = new System.Security.AccessControl.EventWaitHandleSecurity();
            sec.SetSecurityDescriptorSddlForm("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;AU)");
            using var evt = EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, eventName, out bool createdNew, sec);
            bool createdSetOk = evt.Set();
            logger.Info($"HardwareExecutor: Created & Signaled unlock event '{eventName}', setOk={createdSetOk}");
            return createdSetOk;
        }
        catch (Exception ex)
        {
            logger.Error($"HardwareExecutor: Failed to create or signal unlock event '{eventName}': {ex.Message}");
            return false;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        }
    }

    public static int GetSystemVolumeLevel(ITetherLogger? logger = null)
    {
        try
        {
            CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            int hr = enumerator.GetDefaultAudioEndpoint(0, 0, out IMMDevice device);
            if (hr != 0 || device == null) return -1;
            Guid iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            hr = device.Activate(ref iid, 1, IntPtr.Zero, out object comInterface);
            if (hr != 0 || comInterface == null) return -1;
            var vol = (IAudioEndpointVolume)comInterface;
            vol.GetMasterVolumeLevelScalar(out float level);
            Marshal.ReleaseComObject(vol);
            Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
            return (int)Math.Round(level * 100.0f);
        }
        catch { return -1; }
    }

    public static bool SetSystemVolumeLevel(int levelPercent, ITetherLogger? logger = null)
    {
        try
        {
            CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            float scalar = Math.Clamp(levelPercent / 100.0f, 0.0f, 1.0f);
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            int hr = enumerator.GetDefaultAudioEndpoint(0, 0, out IMMDevice device);
            if (hr != 0 || device == null) return false;
            Guid iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            hr = device.Activate(ref iid, 1, IntPtr.Zero, out object comInterface);
            if (hr != 0 || comInterface == null) return false;
            var vol = (IAudioEndpointVolume)comInterface;
            Guid empty = Guid.Empty;
            vol.SetMasterVolumeLevelScalar(scalar, ref empty);
            Marshal.ReleaseComObject(vol);
            Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
            return true;
        }
        catch { return false; }
    }

    public static bool AdjustSystemVolume(int deltaPercent, ITetherLogger? logger = null)
    {
        int current = GetSystemVolumeLevel(logger);
        if (current < 0) current = 50;
        return SetSystemVolumeLevel(current + deltaPercent, logger);
    }

    public static bool ToggleSystemMute(ITetherLogger? logger = null)
    {
        try
        {
            CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.GetDefaultAudioEndpoint(0, 0, out IMMDevice device);
            Guid iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            device.Activate(ref iid, 1, IntPtr.Zero, out object comInterface);
            var vol = (IAudioEndpointVolume)comInterface;
            vol.GetMute(out bool isMuted);
            Guid empty = Guid.Empty;
            vol.SetMute(!isMuted, ref empty);
            Marshal.ReleaseComObject(vol);
            Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
            return true;
        }
        catch { return false; }
    }

    private static bool LaunchInUserSession(string commandLine, ITetherLogger logger)
    {
        uint activeSession = WTSGetActiveConsoleSessionId();
        if (activeSession == 0xFFFFFFFF)
        {
            logger.Warning("HardwareExecutor: No active console session found for launch.");
            return false;
        }

        if (WTSQueryUserToken(activeSession, out IntPtr userToken))
        {
            try
            {
                if (DuplicateTokenEx(userToken, 0x10000000, IntPtr.Zero, 2, 1, out IntPtr primaryToken))
                {
                    try
                    {
                        uint sid = activeSession;
                        SetTokenInformation(primaryToken, TokenSessionId, ref sid, sizeof(uint));

                        IntPtr envBlock = IntPtr.Zero;
                        bool envCreated = CreateEnvironmentBlock(out envBlock, primaryToken, false);

                        try
                        {
                            var si = new STARTUPINFO
                            {
                                cb = Marshal.SizeOf<STARTUPINFO>(),
                                lpDesktop = @"WinSta0\Default"
                            };
                            var pi = new PROCESS_INFORMATION();

                            uint flags = 0x00000010;
                            if (envCreated) flags |= CREATE_UNICODE_ENVIRONMENT;

                            string workingDir = AppContext.BaseDirectory;

                            bool success = CreateProcessAsUser(
                                primaryToken,
                                null,
                                commandLine,
                                IntPtr.Zero,
                                IntPtr.Zero,
                                false,
                                flags,
                                envCreated ? envBlock : IntPtr.Zero,
                                workingDir,
                                ref si,
                                out pi);

                            if (success)
                            {
                                logger.Info($"HardwareExecutor: Successfully launched '{commandLine}' in user session {activeSession} (PID {pi.dwProcessId}).");
                                CloseHandle(pi.hProcess);
                                CloseHandle(pi.hThread);
                                return true;
                            }
                            else
                            {
                                int err = Marshal.GetLastWin32Error();
<<<<<<< HEAD
                                logger.Warning($"HardwareExecutor: CreateProcessAsUser failed with error code {err}. Falling back to ShellExecute.");
=======
                                logger.Warning($"HardwareExecutor: CreateProcessAsUser failed with error code {err}. Failing closed to preserve Session 0 isolation.");
                                return false;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                            }
                        }
                        finally
                        {
                            if (envCreated && envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                        }
                    }
                    finally
                    {
                        CloseHandle(primaryToken);
                    }
                }
            }
            finally
            {
                CloseHandle(userToken);
            }
        }

<<<<<<< HEAD
        try
        {
            Process.Start(new ProcessStartInfo(commandLine) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            logger.Error($"HardwareExecutor: Fallback launch failed for '{commandLine}': {ex.Message}");
            return false;
        }
=======
        logger.Warning($"HardwareExecutor: Unable to launch '{commandLine}' in user session {activeSession}. Failing closed.");
        return false;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    private static void SendKeyPress(byte vkCode, int times)
    {
        for (int i = 0; i < times; i++)
        {
            keybd_event(vkCode, 0, 0, UIntPtr.Zero);
            keybd_event(vkCode, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
    }
}