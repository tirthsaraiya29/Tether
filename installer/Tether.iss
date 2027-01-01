#define MyAppName           "Tether"
#ifndef MyAppVersion
  #define MyAppVersion      "1.2.5"
#endif
#ifndef BuildKind
  #define BuildKind         "r"
#endif
#ifndef TargetArchitecture
  #define TargetArchitecture "x64"
#endif
#define MyAppPublisher      "Tether Project"
#define MyAppURL            "https://github.com/tirthsaraiya29/Tether"
#define MyAppExeName        "Tether.CommunicationService.exe"
#define MyDesktopUIExeName  "Tether.DesktopUI.exe"
#define MyServiceName       "TetherCommService"
#define MyServiceDisplay    "Tether Communication Service"
#define MyServiceDesc       "Tether background communication service: discovery, TLS transport, session orchestration."
#define MyCredProvDll       "TetherCredentialProvider.dll"
#define MyCredProvGuid      "{{c8c8d282-f4f1-451d-96fc-a8b1f783117b}"
#define MyCredProvName      "TetherCredentialProvider"
#define RuleControlTcp      "Tether Control (TCP-In 37123)"
#define RuleDiscoveryUdp    "Tether Discovery (UDP-In 37124)"
#define RuleMdnsUdp         "Tether mDNS (UDP-In 5353)"
#define RuleFileTransferTcp "Tether File Transfer (TCP-In 37124)"
#ifndef PackDir
  #define PackDir           "pack"
#endif
#define UrlVCRedistX64      "https://aka.ms/vs/17/release/vc_redist.x64.exe"
#define UrlDotNetDesktop    "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.13/windowsdesktop-runtime-10.0.13-win-x64.exe"
[Setup]
AppId=
AppName=
AppVersion=
AppVerName= 
AppPublisher=
AppPublisherURL=
AppSupportURL=
AppUpdatesURL=
DefaultDirName=\
DefaultGroupName=
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=dynamic
WizardSizePercent=110
OutputDir=output
OutputBaseFilename=Tether--v-
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
DisableWelcomePage=no
DisableReadyPage=no
AllowNoIcons=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
SetupIconFile=assets\tether.ico
UninstallDisplayIcon=\
UninstallDisplayName= 
[Languages]
Name: "english"
[CustomMessages]
english.InstallServiceTask=Install and configure Tether background service
english.FirewallTask=Configure Windows Firewall rules (TCP 37123, UDP 37124, UDP 5353, TCP 37124)
english.DesktopShortcutTask=Create a desktop shortcut for Tether
english.LaunchUITask=Launch Tether Desktop UI
english.VaultUninstallPrompt=Tether stores encrypted credentials in HKLM\SOFTWARE\Tether.%n%nDo you want to permanently erase this stored vault data?%n%nSelect 'No' to preserve your pairing for future installations.
english.ServiceStarting=Registering and starting ...
english.ServiceStopping=Stopping ...
english.StoppingExisting=Stopping existing Tether service...
english.PreparePrereq=Checking and retrieving prerequisites...
english.KillProcesses=Terminating active Tether processes...
[Tasks]
Name: "installservice"
Name: "firewall"
Name: "desktopshortcut"
Name: "launchui"
[Files]
Source: "{#PackDir}\*"
    Excludes: "{#MyCredProvDll}"
    Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PackDir}\{#MyCredProvDll}"
    Flags: ignoreversion restartreplace uninsremovereadonly 64bit
[Icons]
Name: "{group}\{#MyAppName}"
Name: "{commondesktop}\{#MyAppName}"
[Registry]
Root: HKLM64
    ValueType: string
    Flags: uninsdeletekey
Root: HKLM64
    ValueType: string
    Flags: uninsdeletekey
Root: HKLM64
    ValueType: string
Root: HKLM64
    ValueType: string
    Flags: uninsdeletekey
Root: HKLM64
    ValueType: string
    Flags: uninsdeletekey
Root: HKLM64
Root: HKLM64
Root: HKLM64
    ValueType: string
    Flags: uninsdeletekey
Root: HKLM64
    ValueType: string
Root: HKCR
Root: HKCR
Root: HKCR
Root: HKCR
Root: HKCR
Root: HKCR
[Run]
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
    Parameters: "advfirewall firewall add rule name=""{#RuleControlTcp}"" dir=in action=allow protocol=TCP localport=37123 program=""{app}\{#MyAppExeName}"" profile=private,domain remoteip=localsubnet enable=yes"
    Flags: runhidden waituntilterminated
    Tasks: firewall
Filename: "{sys}\netsh.exe"
    Parameters: "advfirewall firewall add rule name=""{#RuleDiscoveryUdp}"" dir=in action=allow protocol=UDP localport=37124 program=""{app}\{#MyAppExeName}"" profile=private,domain remoteip=localsubnet enable=yes"
    Flags: runhidden waituntilterminated
    Tasks: firewall
Filename: "{sys}\netsh.exe"
    Parameters: "advfirewall firewall add rule name=""{#RuleMdnsUdp}"" dir=in action=allow protocol=UDP localport=5353 program=""{app}\{#MyAppExeName}"" profile=private,domain remoteip=localsubnet enable=yes"
    Flags: runhidden waituntilterminated
    Tasks: firewall
Filename: "{sys}\netsh.exe"
    Parameters: "advfirewall firewall add rule name=""{#RuleFileTransferTcp}"" dir=in action=allow protocol=TCP localport=37124 program=""{app}\{#MyAppExeName}"" profile=private,domain remoteip=localsubnet enable=yes"
    Flags: runhidden waituntilterminated
    Tasks: firewall
Filename: "{app}\{#MyDesktopUIExeName}"
    Description: "{cm:LaunchUITask}"
    Flags: shellexec nowait postinstall skipifsilent
    Tasks: launchui
[UninstallRun]
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
Filename: "{sys}\netsh.exe"
[UninstallDelete]
Type: files
Type: filesandordirs
[Code]
const
  SERVICE_STOPPED          = $00000001
  SERVICE_START_PENDING    = $00000002
  SERVICE_STOP_PENDING     = $00000003
  SERVICE_RUNNING          = $00000004
  SC_MANAGER_CONNECT       = $0001
  SC_MANAGER_CREATE_SERVICE= $0002
  SERVICE_QUERY_STATUS     = $0004
  SERVICE_START            = $0010
  SERVICE_STOP             = $0020
  SERVICE_ALL_ACCESS       = $F01FF
  SERVICE_WIN32_OWN_PROCESS= $00000010
  SERVICE_AUTO_START       = $00000002
  SERVICE_ERROR_NORMAL     = $00000001
type
  TServiceStatus = record
    dwServiceType:             DWORD
    dwCurrentState:            DWORD
    dwControlsAccepted:        DWORD
    dwWin32ExitCode:           DWORD
    dwServiceSpecificExitCode: DWORD
    dwCheckPoint:              DWORD
    dwWaitHint:                DWORD
  end
var
  DownloadPage: TDownloadWizardPage
function OpenSCManager(lpMachineName, lpDatabaseName: string
  external 'OpenSCManagerW@advapi32.dll stdcall'
function OpenService(hSCManager: THandle
  external 'OpenServiceW@advapi32.dll stdcall'
function CreateService(
  hSCManager: THandle
  lpServiceName, lpDisplayName: string
  dwDesiredAccess, dwServiceType, dwStartType, dwErrorControl: DWORD
  lpBinaryPathName, lpLoadOrderGroup: string
  lpdwTagId: DWORD
  lpDependencies, lpServiceStartName, lpPassword: string): THandle
  external 'CreateServiceW@advapi32.dll stdcall'
function StartService(hService: THandle
  external 'StartServiceW@advapi32.dll stdcall'
function QueryServiceStatus(hService: THandle
  external 'QueryServiceStatus@advapi32.dll stdcall'
function ControlService(hService: THandle
  external 'ControlService@advapi32.dll stdcall'
function CloseServiceHandle(hSCObject: THandle): BOOL
  external 'CloseServiceHandle@advapi32.dll stdcall'
procedure SHChangeNotify(wEventId: Integer
  external 'SHChangeNotify@shell32.dll stdcall'
procedure Sleep(dwMilliseconds: DWORD)
  external 'Sleep@kernel32.dll stdcall'
function ServiceExists(const ServiceName: string): Boolean
var
  SCM, Svc: THandle
begin
  Result := False
  SCM := OpenSCManager('', '', SC_MANAGER_CONNECT)
  if SCM <> 0 then
  begin
    try
      Svc := OpenService(SCM, ServiceName, SERVICE_QUERY_STATUS)
      if Svc <> 0 then
      begin
        Result := True
        CloseServiceHandle(Svc)
      end
    finally
      CloseServiceHandle(SCM)
    end
  end
end
function StopServiceIfRunning(const ServiceName: string): Boolean
var
  SCM, Svc: THandle
  Status: TServiceStatus
  Waited: Integer
begin
  Result := True
  SCM := OpenSCManager('', '', SC_MANAGER_CONNECT)
  if SCM = 0 then Exit
  try
    Svc := OpenService(SCM, ServiceName, SERVICE_QUERY_STATUS or SERVICE_STOP)
    if Svc = 0 then Exit
    try
      if QueryServiceStatus(Svc, Status) then
      begin
        if (Status.dwCurrentState = SERVICE_RUNNING) or (Status.dwCurrentState = SERVICE_START_PENDING) then
        begin
          ControlService(Svc, SERVICE_STOP, Status)
          Waited := 0
          while (Status.dwCurrentState <> SERVICE_STOPPED) and (Waited < 20) do
          begin
            Sleep(500)
            Inc(Waited)
            if not QueryServiceStatus(Svc, Status) then Break
          end
          Result := (Status.dwCurrentState = SERVICE_STOPPED)
        end
      end
    finally
      CloseServiceHandle(Svc)
    end
  finally
    CloseServiceHandle(SCM)
  end
end
procedure DeleteServiceSilently(const ServiceName: string)
var
  ResultCode: Integer
begin
  Exec(ExpandConstant('{sys}\sc.exe'), 'delete ' + ServiceName, '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
end
function InstallAndStartTetherService(): Boolean
var
  SCM, Svc: THandle
  BinPath: string
  ResultCode: Integer
begin
  Result := False
  SCM := OpenSCManager('', '', SC_MANAGER_CONNECT or SC_MANAGER_CREATE_SERVICE)
  if SCM = 0 then Exit
  try
    BinPath := '"' + ExpandConstant('{app}\{#MyAppExeName}') + '"'
    Svc := CreateService(
      SCM,
      '{#MyServiceName}',
      '{#MyServiceDisplay}',
      SERVICE_ALL_ACCESS,
      SERVICE_WIN32_OWN_PROCESS,
      SERVICE_AUTO_START,
      SERVICE_ERROR_NORMAL,
      BinPath,
      '', 0, '', '', ''
    )
    if Svc = 0 then
    begin
      Svc := OpenService(SCM, '{#MyServiceName}', SERVICE_ALL_ACCESS)
    end
    if Svc <> 0 then
    begin
      try
        Exec(ExpandConstant('{sys}\sc.exe'),
             'description {#MyServiceName} "{#MyServiceDesc}"',
             '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
        Exec(ExpandConstant('{sys}\sc.exe'),
             'failure {#MyServiceName} reset= 86400 actions= restart/5000/restart/10000/restart/30000',
             '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
        StartService(Svc, 0, 0)
        Result := True
      finally
        CloseServiceHandle(Svc)
      end
    end
  finally
    CloseServiceHandle(SCM)
  end
end
procedure KillProcessByName(const ProcessName: string)
var
  ResultCode: Integer
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM "' + ProcessName + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
end
procedure StopAllTetherProcesses()
begin
  KillProcessByName('{#MyDesktopUIExeName}')
  KillProcessByName('Tether.SessionHelper.exe')
  KillProcessByName('{#MyAppExeName}')
  Sleep(500)
end
function IsVCRedistInstalled(const Arch: String): Boolean
var
  Installed: Cardinal
  RootKey: Integer
begin
  if Arch = 'x64' then
    RootKey := HKLM64
  else
    RootKey := HKLM32
  Result := RegQueryDWordValue(RootKey, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\' + Arch, 'Installed', Installed) and (Installed = 1);
end;
function IsDotNetDesktopInstalled(): Boolean;
var
  BasePath: String;
  FindRec: TFindRec;
  Found: Boolean;
begin
  BasePath := ExpandConstant('\dotnet\shared\Microsoft.WindowsDesktop.App');
  Found := False;
  if FindFirst(BasePath + '\10.*', FindRec) then
  begin
    try
      repeat
        if Pos('10.', FindRec.Name) = 1 then
        begin
          Found := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
  Result := Found;
end;
{ --- Inno Setup Event Hooks --- }
procedure InitializeWizard();
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;
function NextButtonClick(CurPageID: Integer): Boolean;
var
  NeedVcx64, NeedVcx86, NeedDotNet: Boolean;
  Vcx64Path, Vcx86Path, DotNetPath: String;
  ResultCode: Integer;
begin
  Result := True;
  if CurPageID = wpReady then
  begin
    NeedVcx64 := not IsVCRedistInstalled('x64');
    NeedDotNet := not IsDotNetDesktopInstalled();
    if NeedVcx64 or NeedDotNet then
    begin
      DownloadPage.Clear;
      if NeedVcx64 then
        DownloadPage.Add('', 'vc_redist.x64.exe', '');
      if NeedDotNet then
        DownloadPage.Add('', 'dotnet10desktop-x64.exe', '');
      DownloadPage.Show;
      try
        try
          DownloadPage.Download;
        except
          if DownloadPage.AbortedByUser then
            Log('Download aborted by user.')
          else
            SuppressibleMsgBox(AddPeriod(GetExceptionMessage), mbCriticalError, MB_OK, IDOK);
          Result := False;
          Exit;
        end;
        if NeedVcx64 then
        begin
          Vcx64Path := ExpandConstant('\vc_redist.x64.exe');
          Exec(Vcx64Path, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
        end;
        if NeedDotNet then
        begin
          DotNetPath := ExpandConstant('\dotnet10desktop-x64.exe');
          Exec(DotNetPath, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
        end;
      finally
        DownloadPage.Hide;
      end;
    end;
  end;
end;
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if ServiceExists('') then
  begin
    WizardForm.StatusLabel.Caption := ExpandConstant('');
    StopServiceIfRunning('');
    DeleteServiceSilently('');
    Sleep(500);
  end;
  WizardForm.StatusLabel.Caption := ExpandConstant('');
  StopAllTetherProcesses();
end;
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if WizardIsTaskSelected('installservice') then
    begin
      WizardForm.StatusLabel.Caption := ExpandConstant('');
      InstallAndStartTetherService();
    end;
    SHChangeNotify($08000000, 0, 0, 0); { SHCNE_ASSOCCHANGED }
  end;
end;
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  VaultKey: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopServiceIfRunning('');
    DeleteServiceSilently('');
    StopAllTetherProcesses();
    VaultKey := 'SOFTWARE\';
    if MsgBox(ExpandConstant(''), mbConfirmation, MB_YESNO) = IDYES then
    begin
      if RegKeyExists(HKLM64, VaultKey) then
      begin
        RegDeleteKeyIncludingSubkeys(HKLM64, VaultKey);
      end;
      DelTree(ExpandConstant('\'), True, True, True);
    end;
  end;
end;
