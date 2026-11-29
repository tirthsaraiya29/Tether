<<<<<<< HEAD
using System;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks;
using Tether.EventBus;
using Tether.Shared.Events;
using Tether.Shared.IPC;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Ipc;

public sealed class IpcEventRelay
{
    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly Channel<(string json, string eventType, int retriesLeft)> _outbox =
        Channel.CreateBounded<(string, string, int)>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest });

    public IpcEventRelay(IEventBus eventBus, ITetherLogger logger)
    {
        _eventBus = eventBus;
        _logger = logger;
        _eventBus.Subscribe(evt =>
        {
            var json = JsonSerializer.Serialize(evt);
            _outbox.Writer.TryWrite((json, evt.EventType.ToString(), 5));
        });
        _ = Task.Run(DispatcherLoop);
    }

    private async Task DispatcherLoop()
    {
        await foreach (var (json, eventType, retries) in _outbox.Reader.ReadAllAsync())
        {
            try
            {
                using var client = new NamedPipeClientStream(".", IpcConstants.UiPipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                await client.ConnectAsync(1000);
                var bytes = Encoding.UTF8.GetBytes(json);
                await client.WriteAsync(bytes, 0, bytes.Length);
                await client.FlushAsync();
                _logger.Info($"IPC Relay forwarded event {eventType} to UI pipe.");
            }
            catch (Exception ex)
            {
                if (retries > 1)
                {
                    _outbox.Writer.TryWrite((json, eventType, retries - 1));
                    await Task.Delay(300);
                }
                else
                {
                    _logger.Debug($"IpcEventRelay: unable to send {eventType} after retries: {ex.Message}");
                }
            }
        }
    }
}
=======
using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks;
using Tether.EventBus;
using Tether.Shared.Events;
using Tether.Shared.IPC;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Ipc;

public sealed class IpcEventRelay
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static bool IsTrustedUiServer(NamedPipeClientStream pipe)
    {
        try
        {
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid))
            {
                return false;
            }

            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return false;

            try
            {
                var sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (!QueryFullProcessImageName(hProc, 0, sb, ref size)) return false;

                string imagePath = Path.GetFullPath(sb.ToString());
                string installDir = Path.GetFullPath(AppContext.BaseDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                return imagePath.StartsWith(installDir, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(Path.GetFileName(imagePath), "Tether.DesktopUI.exe", StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                CloseHandle(hProc);
            }
        }
        catch
        {
            return false;
        }
    }

    private readonly IEventBus _eventBus;
    private readonly ITetherLogger _logger;
    private readonly Channel<(string json, string eventType, int retriesLeft)> _outbox =
        Channel.CreateBounded<(string, string, int)>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest });

    public IpcEventRelay(IEventBus eventBus, ITetherLogger logger)
    {
        _eventBus = eventBus;
        _logger = logger;
        _eventBus.Subscribe(evt =>
        {
            var json = JsonSerializer.Serialize(evt);
            _outbox.Writer.TryWrite((json, evt.EventType.ToString(), 5));
        });
        _ = Task.Run(DispatcherLoop);
    }

    private async Task DispatcherLoop()
    {
        await foreach (var (json, eventType, retries) in _outbox.Reader.ReadAllAsync())
        {
            try
            {
                using var client = new NamedPipeClientStream(".", IpcConstants.UiPipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                await client.ConnectAsync(1000);

                if (!IsTrustedUiServer(client))
                {
                    _logger.Warning($"IpcEventRelay: Refused to deliver {eventType} to an unverified UI pipe server.");
                    continue;
                }

                var bytes = Encoding.UTF8.GetBytes(json);
                await client.WriteAsync(bytes, 0, bytes.Length);
                await client.FlushAsync();
                _logger.Info($"IPC Relay forwarded event {eventType} to UI pipe.");
            }
            catch (Exception ex)
            {
                if (retries > 1)
                {
                    _outbox.Writer.TryWrite((json, eventType, retries - 1));
                    await Task.Delay(300);
                }
                else
                {
                    _logger.Debug($"IpcEventRelay: unable to send {eventType} after retries: {ex.Message}");
                }
            }
        }
    }
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
