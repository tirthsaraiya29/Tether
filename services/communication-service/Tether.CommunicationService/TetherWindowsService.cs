using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Reflection;
using System.ServiceProcess;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Tether.CommunicationService.Power;
using Tether.CommunicationService.Sessions;
namespace Tether.CommunicationService;
public sealed class TetherWindowsService : ServiceBase
{
    private const int SERVICE_ACCEPT_PRESHUTDOWN = 0x0100;
    private const int SERVICE_CONTROL_PRESHUTDOWN = 0x000F;
    private readonly IHost _host;
    public TetherWindowsService(IHost host)
    {
        _host = host;
        ServiceName = "TetherCommService";
        CanHandlePowerEvent = true;  
        CanHandleSessionChangeEvent = true;  
        CanShutdown = true;  
        EnablePreshutdown();
    }
    private void EnablePreshutdown()
    {
        try
        {
            var field = typeof(ServiceBase).GetField(
                            "_acceptedCommands",
                            BindingFlags.Instance | BindingFlags.NonPublic)
                     ?? typeof(ServiceBase).GetField(
                            "acceptedCommands",
                            BindingFlags.Instance | BindingFlags.NonPublic);
            if (field is null)
            {
                System.Diagnostics.Debug.WriteLine(
                    "EnablePreshutdown: accepted-commands field not found. " +
                    "Preshutdown will not be delivered; OnShutdown remains the fallback.");
                return;
            }
            int current = (int)field.GetValue(this)!;
            if ((current & SERVICE_ACCEPT_PRESHUTDOWN) != 0)
            {
                return; 
            }
            field.SetValue(this, current | SERVICE_ACCEPT_PRESHUTDOWN);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"EnablePreshutdown failed: {ex.Message}");
        }
    }
    protected override void OnStart(string[] args)
    {
        try
        {
            _host.Start();
        }
        catch (Exception ex)
        {
            try
            {
                _host.Services.GetService<ILogger<TetherWindowsService>>()?
                    .LogCritical(ex, "TetherCommService failed during host startup.");
            }
            catch { }
            try
            {
                EventLog.WriteEntry(
                    "TetherCommService",
                    $"TetherCommService failed during OnStart.{Environment.NewLine}{ex}",
                    EventLogEntryType.Error);
            }
            catch { }
            throw;
        }
    }
    protected override void OnStop()
    {
        StopHost(TimeSpan.FromSeconds(20));
    }
    protected override void OnShutdown()
    {
        var watcher = _host.Services.GetService<PowerEventWatcher>();
        watcher?.RecordInitiated(TetherPowerEventType.Shutdown, "ServiceBase.OnShutdown");
        FlushPowerEventToPhone(TimeSpan.FromSeconds(1));
    }
    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        var watcher = _host.Services.GetService<PowerEventWatcher>();
        if (watcher is null) return true;
        var type = powerStatus switch
        {
            PowerBroadcastStatus.Suspend => TetherPowerEventType.Sleep,
            PowerBroadcastStatus.ResumeSuspend => TetherPowerEventType.Resume,
            PowerBroadcastStatus.ResumeAutomatic => TetherPowerEventType.Resume,
            PowerBroadcastStatus.ResumeCritical => TetherPowerEventType.Resume,
            _ => TetherPowerEventType.None,
        };
        if (type != TetherPowerEventType.None)
            watcher.RecordInitiated(type, "ServiceBase.OnPowerEvent");
        return true;
    }
    protected override void OnSessionChange(SessionChangeDescription change)
    {
        var watcher = _host.Services.GetService<PowerEventWatcher>();
        if (watcher is null) return;
        var type = change.Reason switch
        {
            SessionChangeReason.SessionLock => TetherPowerEventType.Lock,
            SessionChangeReason.SessionUnlock => TetherPowerEventType.Unlock,
            SessionChangeReason.SessionLogon => TetherPowerEventType.Unlock,
            SessionChangeReason.SessionLogoff => TetherPowerEventType.Logoff,
            _ => TetherPowerEventType.None,
        };
        if (change.Reason == SessionChangeReason.SessionLock ||
            change.Reason == SessionChangeReason.SessionUnlock ||
            change.Reason == SessionChangeReason.SessionLogon ||
            change.Reason == SessionChangeReason.SessionLogoff)
        {
            Capabilities.HardwareExecutor.ResetUnlockEvent(@"Global\TetherPhoneAppUnlocked");
            Capabilities.HardwareExecutor.ResetUnlockEvent(@"Global\TetherUnlockPromptRequested");
        }
        if (change.Reason == SessionChangeReason.SessionLogon || change.Reason == SessionChangeReason.SessionUnlock)
        {
            try { FileTransfer.TokenStore.RefreshLocalUiTokenAcl(); } catch { }
        }
        if (type != TetherPowerEventType.None)
            watcher.RecordInitiated(type, "ServiceBase.OnSessionChange", change.SessionId);
    }
    protected override void OnCustomCommand(int command)
    {
        base.OnCustomCommand(command);
        if (command == SERVICE_CONTROL_PRESHUTDOWN)
        {
            var watcher = _host.Services.GetService<PowerEventWatcher>();
            watcher?.RecordInitiated(TetherPowerEventType.Shutdown, "ServiceBase.OnCustomCommand.PRESHUTDOWN");
            FlushPowerEventToPhone(TimeSpan.FromSeconds(2));
            StopHost(TimeSpan.FromSeconds(2));
        }
    }
    private void FlushPowerEventToPhone(TimeSpan budget)
    {
        try
        {
            var notifier = _host.Services.GetService<PowerEventNotifier>();
            var sessions = _host.Services.GetService<SessionManager>();
            if (notifier is null || sessions is null) return;
            notifier.FlushToSession(json => sessions.TryBroadcastRawFrameBlocking(json, budget));
        }
        catch
        {
        }
    }
    private void StopHost(TimeSpan timeout)
    {
        try { _host.StopAsync(timeout).GetAwaiter().GetResult(); }
        catch {  }
    }
}
