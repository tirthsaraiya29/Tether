<<<<<<< HEAD
﻿using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
=======
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Tether.Shared.Events;
using Tether.Shared.IPC;

namespace Tether.DesktopUI
{
    public partial class App : Application
    {
        private static Mutex? _singleInstanceMutex;
        private const string MutexName = "TetherDesktopUISingleInstanceMutex";
        private const string InstancePipeName = "TetherDesktopUIInstancePipe";
        private CancellationTokenSource? _pipeCts;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Intercept fatal XAML and UI Thread crashes
            this.DispatcherUnhandledException += (sender, args) =>
            {
                MessageBox.Show($"UI Crash: {args.Exception.Message}\n\n{args.Exception.InnerException?.Message}",
                                "Tether Fatal Error",
                                MessageBoxButton.OK,
                                MessageBoxImage.Error);

                args.Handled = true;
                Environment.Exit(1);
            };

            // Intercept background thread and early memory allocation crashes
            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    MessageBox.Show($"Core Crash: {ex.Message}\n\n{ex.InnerException?.Message}",
                                    "Tether Fatal Error",
                                    MessageBoxButton.OK,
                                    MessageBoxImage.Error);
                }
            };

            // Check for elevated helper commands before single instance check
            if (e.Args.Length > 0 && e.Args[0].Equals("--restart-service", StringComparison.OrdinalIgnoreCase))
            {
                // Launched elevated from the UI after a UAC prompt.
                ServiceControl.Restart(_ => { });
                Environment.Exit(0);
                return;
            }

<<<<<<< HEAD
            if (e.Args.Length > 0 && e.Args[0].Equals("--commit-vault-stdin", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string? hex = Console.ReadLine();
                    if (!string.IsNullOrEmpty(hex))
                    {
                        byte[] payload = Convert.FromHexString(hex.Trim());
                        using var secretsKey = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Tether\CredentialProvider\Secrets", true);
                        secretsKey?.SetValue("EncryptedPassword", payload, Microsoft.Win32.RegistryValueKind.Binary);

                        using var rootKey = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Tether\CredentialProvider", true);
                        rootKey?.SetValue("VaultDaclVersion", 2, Microsoft.Win32.RegistryValueKind.DWord);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed writing vault secret: {ex.Message}", "Tether Vault Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                Environment.Exit(0);
                return;
            }

=======
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            _singleInstanceMutex = new Mutex(true, MutexName, out bool isNewInstance);

            if (!isNewInstance)
            {
                // Send arguments to running instance and exit duplicate process
                SendArgsToRunningInstance(e.Args);
                Environment.Exit(0);
                return;
            }

            // Start pipe server to receive args from secondary instances
            StartInstancePipeServer();

            base.OnStartup(e);

            // Handle initial launch arguments if any
            if (e.Args.Length > 0)
            {
                ProcessLaunchArgs(e.Args);
            }
        }

        private static void SendArgsToRunningInstance(string[] args)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", InstancePipeName, PipeDirection.Out);
                client.Connect(1000);
                string json = JsonSerializer.Serialize(args);
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                client.Write(bytes, 0, bytes.Length);
            }
            catch { }
        }

<<<<<<< HEAD
        private void StartInstancePipeServer()
        {
            _pipeCts = new CancellationTokenSource();
=======
        public static PipeSecurity CreateInstancePipeSecurity()
        {
            var pipeSecurity = new PipeSecurity();
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.ReadWrite,
                AccessControlType.Deny));
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AnonymousSid, null),
                PipeAccessRights.ReadWrite,
                AccessControlType.Deny));

            var currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser != null)
            {
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    currentUser,
                    PipeAccessRights.ReadWrite,
                    AccessControlType.Allow));
            }

            return pipeSecurity;
        }

        private void StartInstancePipeServer()
        {
            _pipeCts = new CancellationTokenSource();
            var pipeSecurity = CreateInstancePipeSecurity();

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            Task.Run(async () =>
            {
                while (!_pipeCts.Token.IsCancellationRequested)
                {
                    try
                    {
<<<<<<< HEAD
                        using var server = new NamedPipeServerStream(InstancePipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
=======
                        using var server = NamedPipeServerStreamAcl.Create(
                            InstancePipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous,
                            0,
                            0,
                            pipeSecurity);
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                        await server.WaitForConnectionAsync(_pipeCts.Token);

                        using var ms = new MemoryStream();
                        await server.CopyToAsync(ms, _pipeCts.Token);
                        string json = Encoding.UTF8.GetString(ms.ToArray());
                        var args = JsonSerializer.Deserialize<string[]>(json);

                        if (args != null && args.Length > 0)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                ProcessLaunchArgs(args);
                                if (MainWindow != null)
                                {
                                    if (MainWindow.WindowState == WindowState.Minimized)
                                        MainWindow.WindowState = WindowState.Normal;
                                    MainWindow.Activate();
                                }
                            });
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch { }
                }
            }, _pipeCts.Token);
        }

<<<<<<< HEAD
=======
        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            base.OnSessionEnding(e);
            try
            {
                var evt = new Tether.Shared.Events.TetherEvent
                {
                    EventType = e.ReasonSessionEnding == ReasonSessionEnding.Logoff
                        ? Tether.Shared.Events.TetherEventType.POWER_EVENT_DETECTED
                        : Tether.Shared.Events.TetherEventType.SHUTDOWN_INITIATED,
                    Source = "DesktopUI.SessionEnding",
                    PayloadJson = e.ReasonSessionEnding == ReasonSessionEnding.Logoff
                        ? "{\"eventType\":\"LOGOFF\"}"
                        : "{\"eventType\":\"SHUTDOWN\"}"
                };
                string json = System.Text.Json.JsonSerializer.Serialize(evt);
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
                using var client = new NamedPipeClientStream(
                    serverName: ".",
                    pipeName: Tether.Shared.IPC.IpcConstants.PipeName,
                    direction: PipeDirection.InOut,
                    options: PipeOptions.Asynchronous,
                    impersonationLevel: System.Security.Principal.TokenImpersonationLevel.Impersonation);
                client.Connect(300);
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
            }
            catch { }
        }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        public static void ProcessLaunchArgs(string[] args) => ProcessLaunchArgs(args, out _);

        public static bool ProcessLaunchArgs(string[] args, out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }
    }
}
