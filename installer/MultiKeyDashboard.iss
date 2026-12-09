; MultiKey Dashboard - setup program (Inno Setup 6.5 or newer)
; Build it with installer\build.ps1, which publishes the app into installer\publish first.
;
; The setup:
;   - installs the app to Program Files (it runs as administrator, so it must not live in a
;     folder the user can write to),
;   - downloads what the app needs from the official sources: the Interception keyboard driver,
;     and the WebView2 runtime when it is missing; optionally VB-Audio Virtual Cable and PawnIO,
;   - registers scheduled tasks: one the shortcuts use to open the app with admin rights and no
;     UAC prompt, and (if chosen) one that starts it in the tray at sign-in,
;   - removes the older per-user copy, and asks for a restart when a driver was installed.

#ifndef AppVersion
  #define AppVersion "2.0.1"
#endif
#define AppName "MultiKey Dashboard"
#define AppExe "MultiKeyDashboard.exe"
#define RepoUrl "https://github.com/Taha-Imhamed/solid-potato"

#define InterceptionUrl "https://github.com/oblitum/Interception/releases/download/v1.0.1/Interception.zip"
#define WebView2Url "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
#define VbCableUrl "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip"
#define PawnIOUrl "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe"

[Setup]
AppId={{8C6F2A4E-6B1D-4F2A-9E57-3D1B7A4C9E21}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Taha Imhamed
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=Output
OutputBaseFilename=MultiKeyDashboard-Setup-{#AppVersion}
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
VersionInfoCompany=Taha Imhamed
LicenseFile=..\LICENSE
InfoBeforeFile=privacy.txt
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
UsedUserAreasWarning=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"
Name: "autostart"; Description: "Start MultiKey Dashboard in the tray when I sign in (adds a Windows scheduled task that runs it with administrator rights, without a prompt)"
Name: "interception"; Description: "Install the Interception keyboard driver (required to tell keyboards apart; needs a restart)"; Check: not InterceptionInstalled
Name: "vbcable"; Description: "Install VB-Audio Virtual Cable (play the soundboard and voice effects into your mic)"; Flags: unchecked; Check: not VbCableInstalled
Name: "pawnio"; Description: "Install PawnIO (shows CPU and motherboard temperatures)"; Flags: unchecked; Check: not PawnIOInstalled

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; The older per-user copy and its shortcuts (before this setup program existed).
Type: filesandordirs; Name: "{localappdata}\Programs\MultiKeyDashboard"
Type: files; Name: "{userstartup}\{#AppName}.lnk"
Type: files; Name: "{userdesktop}\{#AppName}.lnk"

[Icons]
; The shortcuts start the app through its scheduled task: admin rights, no UAC prompt.
Name: "{autoprograms}\{#AppName}"; Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""MultiKeyDashboard (open)"""; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"; Comment: "Open {#AppName}"; Flags: runminimized
Name: "{userdesktop}\{#AppName}"; Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""MultiKeyDashboard (open)"""; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"; Comment: "Open {#AppName}"; Flags: runminimized; Tasks: desktopicon

[Run]
; Post-install entries run as the original (non-admin) user by default, and the app requires
; admin: start it with Setup's own rights instead.
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName} now"; Flags: postinstall nowait skipifsilent runascurrentuser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "StopApp"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""MultiKeyDashboard"" /F"; Flags: runhidden; RunOnceId: "DeleteLogonTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""MultiKeyDashboard (open)"" /F"; Flags: runhidden; RunOnceId: "DeleteOpenTask"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""MultiKey Dashboard Remote"""; Flags: runhidden; RunOnceId: "DeleteFirewallRule"

[Messages]
FinishedRestartMessage=A driver was installed, so Windows needs to restart before your keyboards can be told apart.%n%nRestart now?

[Code]
var
  DownloadPage: TDownloadWizardPage;
  RestartNeeded: Boolean;

function InterceptionInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{sys}\drivers\keyboard.sys'));
end;

function VbCableInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{sys}\drivers\vbaudio_cable64_win10.sys'))
    or FileExists(ExpandConstant('{sys}\drivers\vbaudio_cable64_win7.sys'));
end;

function PawnIOInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO');
end;

function WebView2Installed: Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
      and (Version <> '') and (Version <> '0.0.0.0'))
    or (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
      and (Version <> '') and (Version <> '0.0.0.0'));
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage('Downloading components',
    'Setup is downloading what MultiKey Dashboard needs from the official sources.', @OnDownloadProgress);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID <> wpReady then Exit;

  DownloadPage.Clear;
  // Always: the 64-bit interception.dll the app loads comes from the same release as the driver.
  DownloadPage.Add('{#InterceptionUrl}', 'Interception.zip', '');
  if not WebView2Installed then
    DownloadPage.Add('{#WebView2Url}', 'MicrosoftEdgeWebview2Setup.exe', '');
  if WizardIsTaskSelected('vbcable') then
    DownloadPage.Add('{#VbCableUrl}', 'VBCABLE_Driver_Pack.zip', '');
  if WizardIsTaskSelected('pawnio') then
    DownloadPage.Add('{#PawnIOUrl}', 'PawnIO_setup.exe', '');

  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if DownloadPage.AbortedByUser then
        Log('Download cancelled by the user.')
      else
        SuppressibleMsgBox('A download failed: ' + GetExceptionMessage + #13#10#13#10 +
          'Check your internet connection and click Install again.', mbCriticalError, MB_OK, IDOK);
      Result := False;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  // Close a running copy (old or new) so its files can be replaced.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExe} /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

function Unzip(const ZipFile, Dest: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -ExecutionPolicy Bypass -Command "Expand-Archive -LiteralPath ''' + ZipFile +
    ''' -DestinationPath ''' + Dest + ''' -Force"', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if not Result then Log('Could not extract ' + ZipFile + ' (exit code ' + IntToStr(Code) + ')');
end;

procedure RunStep(const Status, FileName, Params: String; Show: Integer);
var
  Code: Integer;
begin
  WizardForm.StatusLabel.Caption := Status;
  if not Exec(FileName, Params, ExtractFileDir(FileName), Show, ewWaitUntilTerminated, Code) then
    Log('Could not start ' + FileName)
  else
    Log(FileName + ' exited with code ' + IntToStr(Code));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Tmp: String;
begin
  if CurStep <> ssPostInstall then Exit;
  Tmp := ExpandConstant('{tmp}');

  // Interception: the DLL next to the app, and the driver itself when chosen.
  WizardForm.StatusLabel.Caption := 'Setting up the Interception keyboard driver...';
  if Unzip(Tmp + '\Interception.zip', Tmp + '\interception') then
  begin
    if not CopyFile(Tmp + '\interception\Interception\library\x64\interception.dll',
      ExpandConstant('{app}\interception.dll'), False) then
      Log('Could not copy interception.dll');
    if WizardIsTaskSelected('interception') then
    begin
      RunStep('Installing the Interception keyboard driver...',
        Tmp + '\interception\Interception\command line installer\install-interception.exe', '/install', SW_HIDE);
      RestartNeeded := True;
    end;
  end;

  if FileExists(Tmp + '\MicrosoftEdgeWebview2Setup.exe') then
    RunStep('Installing the Microsoft Edge WebView2 runtime...', Tmp + '\MicrosoftEdgeWebview2Setup.exe', '/silent /install', SW_HIDE);

  // These two show their own (short) setup windows.
  if WizardIsTaskSelected('vbcable') and Unzip(Tmp + '\VBCABLE_Driver_Pack.zip', Tmp + '\vbcable') then
  begin
    RunStep('Installing VB-Audio Virtual Cable (click "Install Driver")...', Tmp + '\vbcable\VBCABLE_Setup_x64.exe', '', SW_SHOW);
    RestartNeeded := True;
  end;
  if WizardIsTaskSelected('pawnio') and FileExists(Tmp + '\PawnIO_setup.exe') then
    RunStep('Installing PawnIO...', Tmp + '\PawnIO_setup.exe', '', SW_SHOW);

  // Scheduled tasks: start at sign-in and open from the shortcuts, with admin rights and no prompt.
  if WizardIsTaskSelected('autostart') then
    RunStep('Registering MultiKey Dashboard to start with Windows...', ExpandConstant('{app}\{#AppExe}'), '--register-tasks', SW_HIDE)
  else
    RunStep('Registering the MultiKey Dashboard shortcuts...', ExpandConstant('{app}\{#AppExe}'), '--register-tasks --no-autostart', SW_HIDE);
end;

function NeedRestart: Boolean;
begin
  Result := RestartNeeded;
end;
