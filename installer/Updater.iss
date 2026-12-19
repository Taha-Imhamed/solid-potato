; MultiKey Dashboard - updater (Inno Setup 6.5 or newer). Built by installer\build.ps1.
;
; A small program for people who already have MultiKey Dashboard. It:
;   1. finds the installed version (or the older per-user copy from before the setup existed),
;   2. reads latest.json from the newest GitHub release (version, setup file, SHA-256),
;   3. if that is newer, downloads the setup, checks its SHA-256, and runs it as an update.
; The setup backs up the user's data first and keeps it in place, so no settings are lost.
;
; Testing: MultiKeyDashboard-Updater.exe /MANIFEST=<url of a latest.json>

#ifndef AppVersion
  #define AppVersion "2.2.0"
#endif
#define RepoUrl "https://github.com/Taha-Imhamed/solid-potato"
#define ManifestUrl RepoUrl + "/releases/latest/download/latest.json"

[Setup]
AppId={{5B0D9E63-2F4A-4C7B-9A1E-6D3C8B2F7A40}
AppName=MultiKey Dashboard Updater
AppVersion={#AppVersion}
AppPublisher=Taha Imhamed
AppPublisherURL={#RepoUrl}
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
DisableWelcomePage=no
DisableReadyPage=yes
DisableFinishedPage=yes
OutputDir=Output
OutputBaseFilename=MultiKeyDashboard-Updater
SetupIconFile=..\Assets\app.ico
VersionInfoVersion={#AppVersion}
VersionInfoProductName=MultiKey Dashboard Updater
VersionInfoDescription=Updates MultiKey Dashboard and keeps your settings
VersionInfoCompany=Taha Imhamed
WizardStyle=modern
WizardSizePercent=100
SetupLogging=yes

[Messages]
WelcomeLabel1=Update MultiKey Dashboard
ButtonInstall=&Update

[Code]
const
  UninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{8C6F2A4E-6B1D-4F2A-9E57-3D1B7A4C9E21}_is1';

var
  Installed, Latest, SetupUrl, SetupSha, SetupName, Notes: String;
  PortableCopy: Boolean;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

// The text value of "key": "value" in a small flat JSON file.
function JsonValue(const Json, Key: String): String;
var
  P, Q: Integer;
  Rest: String;
begin
  Result := '';
  P := Pos('"' + Key + '"', Json);
  if P = 0 then Exit;
  Rest := Copy(Json, P + Length(Key) + 2, MaxInt);
  P := Pos(':', Rest);
  if P = 0 then Exit;
  Rest := Copy(Rest, P + 1, MaxInt);
  P := Pos('"', Rest);
  if P = 0 then Exit;
  Rest := Copy(Rest, P + 1, MaxInt);
  Q := Pos('"', Rest);
  if Q = 0 then Exit;
  Result := Copy(Rest, 1, Q - 1);
end;

// Next number of a dotted version string; removes it from S.
function NextPart(var S: String): Integer;
var
  P: Integer;
begin
  P := Pos('.', S);
  if P = 0 then
  begin
    Result := StrToIntDef(S, 0);
    S := '';
  end
  else
  begin
    Result := StrToIntDef(Copy(S, 1, P - 1), 0);
    S := Copy(S, P + 1, MaxInt);
  end;
end;

// < 0 when A is older than B, 0 when equal, > 0 when newer.
function CompareVersions(A, B: String): Integer;
var
  I, X, Y: Integer;
begin
  Result := 0;
  for I := 1 to 4 do
  begin
    X := NextPart(A);
    Y := NextPart(B);
    if X <> Y then
    begin
      Result := X - Y;
      Exit;
    end;
  end;
end;

function FindInstalled: Boolean;
var
  Old: String;
begin
  Result := RegQueryStringValue(HKLM64, UninstallKey, 'DisplayVersion', Installed)
    or RegQueryStringValue(HKLM32, UninstallKey, 'DisplayVersion', Installed);
  PortableCopy := False;
  if not Result then
  begin
    // Before the setup program existed, the app was copied to the user's Programs folder.
    Old := ExpandConstant('{localappdata}\Programs\MultiKeyDashboard\MultiKeyDashboard.exe');
    if FileExists(Old) then
    begin
      if not GetVersionNumbersString(Old, Installed) then Installed := 'an older version';
      PortableCopy := True;
      Result := True;
    end;
  end;
end;

function InitializeSetup: Boolean;
var
  Manifest, Json: AnsiString;
  ManifestUrl: String;
  ErrorCode: Integer;
begin
  Result := False;

  if not FindInstalled then
  begin
    if SuppressibleMsgBox('MultiKey Dashboard is not installed on this PC, so there is nothing to update.' + #13#10#13#10 +
      'Open the download page to get the full setup?', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', '{#RepoUrl}/releases/latest', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    Exit;
  end;

  ManifestUrl := ExpandConstant('{param:MANIFEST|{#ManifestUrl}}');
  try
    DownloadTemporaryFile(ManifestUrl, 'latest.json', '', @OnDownloadProgress);
    if not LoadStringFromFile(ExpandConstant('{tmp}\latest.json'), Json) then
      RaiseException('The update information could not be read.');
  except
    SuppressibleMsgBox('Could not check for updates: ' + GetExceptionMessage + #13#10#13#10 +
      'Check your internet connection and try again.', mbCriticalError, MB_OK, IDOK);
    Exit;
  end;

  Latest := JsonValue(Json, 'version');
  SetupUrl := JsonValue(Json, 'url');
  SetupSha := Lowercase(JsonValue(Json, 'sha256'));
  SetupName := JsonValue(Json, 'file');
  Notes := JsonValue(Json, 'notes');
  if (Latest = '') or (SetupUrl = '') or (Length(SetupSha) <> 64) or (SetupName = '') then
  begin
    SuppressibleMsgBox('The update information from GitHub is incomplete. Please try again later.', mbCriticalError, MB_OK, IDOK);
    Exit;
  end;

  if (not PortableCopy) and (CompareVersions(Installed, Latest) >= 0) then
  begin
    SuppressibleMsgBox('MultiKey Dashboard is up to date (version ' + Installed + ').', mbInformation, MB_OK, IDOK);
    Exit;
  end;

  Result := True;
end;

procedure InitializeWizard;
begin
  WizardForm.WelcomeLabel2.Caption :=
    'Installed: ' + Installed + #13#10 +
    'Newest:     ' + Latest + #13#10#13#10 +
    'The updater downloads the new version from GitHub, checks that the download is genuine, and installs it over your current one.' + #13#10#13#10 +
    'Your settings, keyboards, key bindings, sounds and icons are kept. A backup of them is saved first in your MultiKey Dashboard data folder (backups).' + #13#10#13#10 +
    'MultiKey Dashboard closes while it updates and opens again afterwards. Windows will ask for administrator permission.';
end;

// Runs after the user clicks Update (and in silent mode): download, verify, install.
// A non-empty result stops the updater with that message; nothing has been changed then.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  Params, LogFile, SetupFile: String;
begin
  Result := '';
  WizardForm.PreparingLabel.Caption := 'Downloading MultiKey Dashboard ' + Latest + ' from GitHub...';
  try
    // The download is rejected unless its SHA-256 matches latest.json.
    DownloadTemporaryFile(SetupUrl, SetupName, SetupSha, @OnDownloadProgress);
  except
    Result := 'The download failed: ' + GetExceptionMessage + #13#10#13#10 +
      'Nothing was changed. Check your internet connection and try again.';
    Exit;
  end;
  SetupFile := ExpandConstant('{tmp}\') + SetupName;
  Log('Downloaded and verified ' + SetupFile);

  LogFile := ExpandConstant('{localappdata}\Temp\MultiKeyDashboard-update.log');
  if PortableCopy then
    // First proper install: let the user pick the options in the full setup.
    Params := '/LOG="' + LogFile + '"'
  else
    // Same options as last time; the setup shows its progress but asks no questions.
    Params := '/SILENT /SUPPRESSMSGBOXES /NORESTART /LOG="' + LogFile + '"';

  WizardForm.PreparingLabel.Caption := 'Installing the update...';
  // "open" lets Windows show the administrator prompt the setup asks for.
  if not ShellExec('open', SetupFile, Params, '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
  begin
    Result := 'The update could not start: ' + SysErrorMessage(Code) + #13#10#13#10 + 'Nothing was changed.';
    Exit;
  end;
  Log('Setup exited with code ' + IntToStr(Code));

  if Code <> 0 then
    Result := 'The update did not finish (code ' + IntToStr(Code) + '). Your settings are safe: they were backed up and left in place.' + #13#10#13#10 +
      'Details are in ' + LogFile
  else
    SuppressibleMsgBox('MultiKey Dashboard was updated to ' + Latest + '. Your settings were kept.', mbInformation, MB_OK, IDOK);
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  Confirm := False;
end;
