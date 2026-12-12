; Dual LCD admin installer. One permission prompt, then the helper finishes setup.
; The executable name must not contain USBLCD (TRCC kills those processes).
; WinRing0 is never downloaded or installed.
; Every payload is required: ISCC stops with an error when one is missing, so a
; release can never ship without PawnIO, the virtual display driver or the signed
; Trofeo catalog. Run scripts\fetch-prereqs.ps1 and scripts\sign-trofeo-driver.ps1 first.

#define MyAppName "Dual LCD"
#define MyAppExe "DualLcd.exe"
#define MyAppMutex "Local\DualLcd.Instance"
#define MyAppVersion "0.3.0"
#define MyAppId "{{A7B3E1C4-9D2F-4C6A-8E15-2F0B6D9A4C31}"

#define PawnIoSha "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032"
#define VddZipSha "9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066"

; The exact arguments the installer gives the helper. DualLcd.Tests parses this
; line with HelperProtocol.TryParse, so the two can never drift apart again.
#define HelperSetupArgs '--setup-all --pipe-none --log "{app}\helper-setup.log"'

#if !FileExists(AddBackslash(SourcePath) + "prereqs\PawnIO_setup.exe")
  #error Missing installer\prereqs\PawnIO_setup.exe. Run scripts\fetch-prereqs.ps1.
#endif
#if !FileExists(AddBackslash(SourcePath) + "prereqs\vdd-driver-x64.zip")
  #error Missing installer\prereqs\vdd-driver-x64.zip. Run scripts\fetch-prereqs.ps1.
#endif
#if !FileExists(AddBackslash(SourcePath) + "drivers\dual-lcd-trofeo.cat")
  #error Missing installer\drivers\dual-lcd-trofeo.cat. Run scripts\sign-trofeo-driver.ps1.
#endif
#if !FileExists(AddBackslash(SourcePath) + "..\dist\win-x64\DualLcd.Helper.exe.sha256")
  #error Missing the helper checksum. Run scripts\build-installer.ps1.
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Dual LCD
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
OutputDir=..\dist
OutputBaseFilename=DualLcd-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
AppMutex={#MyAppMutex}
CloseApplications=force
UninstallDisplayIcon={app}\{#MyAppExe}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
ShowComponentSizes=no
SetupLogging=yes

[Tasks]
Name: "startup"; Description: "Start Dual LCD with Windows"; GroupDescription: "Startup:"; Flags: checkedonce
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: checkedonce

[Files]
Source: "..\dist\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "drivers\dual-lcd-trofeo.inf"; DestDir: "{app}\payloads"; Flags: ignoreversion
Source: "drivers\dual-lcd-trofeo.cat"; DestDir: "{app}\payloads"; Flags: ignoreversion
Source: "drivers\dual-lcd-trofeo.cer"; DestDir: "{app}\payloads"; Flags: ignoreversion
Source: "prereqs\PawnIO_setup.exe"; DestDir: "{app}\payloads"; Flags: ignoreversion
Source: "prereqs\vdd-driver-x64.zip"; DestDir: "{app}\payloads"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExe}"; Parameters: "--register-startup"; Flags: runhidden runasoriginaluser waituntilterminated; Tasks: startup
Filename: "{app}\{#MyAppExe}"; Description: "Open Dual LCD"; Flags: postinstall nowait skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\DualLcd.Helper.exe"; Parameters: "--restore-vendor-autostart --pipe-none"; Flags: runhidden waituntilterminated; RunOnceId: "RestoreVendorAutostart"
Filename: "{app}\DualLcd.Helper.exe"; Parameters: "--restore-vdd-settings --pipe-none"; Flags: runhidden waituntilterminated; RunOnceId: "RestoreVddSettings"
Filename: "{app}\DualLcd.Helper.exe"; Parameters: "--remove-vdd --pipe-none"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveVdd"
Filename: "{app}\DualLcd.Helper.exe"; Parameters: "--unbind-winusb --vid 0416 --pid 5408 --pipe-none"; Flags: runhidden waituntilterminated; RunOnceId: "UnbindTrofeo5408"
Filename: "{app}\DualLcd.Helper.exe"; Parameters: "--unbind-winusb --vid 0416 --pid 5409 --pipe-none"; Flags: runhidden waituntilterminated; RunOnceId: "UnbindTrofeo5409"

[Code]
var
  RemovePawnIo: Boolean;
  HelperNeedsRestart: Boolean;

function InitializeSetup(): Boolean;
var
  SetupFile, Version: String;
begin
  Result := True;
  HelperNeedsRestart := False;
  SetupFile := ExpandConstant('{srcexe}');
  if GetVersionNumbersString(SetupFile, Version) then
    Log('Setup version ' + Version);
  Log('PawnIO sha {#PawnIoSha} VDD sha {#VddZipSha}');
end;

{ An older per-user copy lives under the signed-in user's profile, so its
  uninstaller has to run as that user, not as the elevated admin account. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Uninstall: String;
  ResultCode: Integer;
begin
  Result := '';
  NeedsRestart := False;
  if RegQueryStringValue(HKCU, ExpandConstant('Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppId}_is1'), 'QuietUninstallString', Uninstall) then
  begin
    if ExecAsOriginalUser(ExpandConstant('{cmd}'), '/c "' + Uninstall + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
      Log('Removed the older per-user install.')
    else
      Log('The older per-user install could not be removed (code ' + IntToStr(ResultCode) + '). Continuing.');
  end;
end;

procedure CopyHelperLog(const Path: String);
var
  Lines: TArrayOfString;
  I: Integer;
begin
  if LoadStringsFromFile(Path, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do
      Log('helper: ' + Lines[I]);
end;

procedure RunHelperSetup();
var
  ResultCode: Integer;
begin
  WizardForm.StatusLabel.Caption := 'Setting up your screens…';
  WizardForm.ProgressGauge.Style := npbstMarquee;
  try
    if not Exec(ExpandConstant('{app}\DualLcd.Helper.exe'), ExpandConstant('{#HelperSetupArgs}'), ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      Log('The setup helper did not start: ' + SysErrorMessage(ResultCode))
    else
    begin
      Log('Setup helper exit code ' + IntToStr(ResultCode));
      if ResultCode = 3010 then
        HelperNeedsRestart := True
      else if ResultCode <> 0 then
        Log('Some setup steps did not finish. Dual LCD offers them again inside the app.');
    end;
    CopyHelperLog(ExpandConstant('{app}\helper-setup.log'));
  finally
    WizardForm.ProgressGauge.Style := npbstNormal;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    RunHelperSetup();
end;

function NeedRestart(): Boolean;
begin
  Result := HelperNeedsRestart;
end;

[UninstallDelete]
Type: files; Name: "{app}\helper-setup.log"
Type: files; Name: "{app}\*.log"
Type: filesandordirs; Name: "{app}\payloads"
Type: dirifempty; Name: "{app}"

[Code]
{ Uninstall code may never call ExecAsOriginalUser: Inno Setup raises a fatal
  runtime error for it during uninstall. Everything below uses Exec or the
  registry functions only. DualLcd.Tests enforces this. }

{ Ask a running Dual LCD to close, then make sure it is gone so no file is locked. }
procedure StopRunningApp();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#MyAppExe} /T', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1500);
  { A non-zero exit only means Dual LCD was not running. }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#MyAppExe} /T /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM DualLcd.Helper.exe /T /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure RemoveStartupEntries();
begin
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'DualLcd');
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Dual LCD');
  RegDeleteValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Run', 'DualLcd');
  RegDeleteValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Dual LCD');
end;

{ A silent uninstall (upgrades, winget, scripts) never shows a question; PawnIO stays. }
function InitializeUninstall(): Boolean;
begin
  Result := True;
  RemovePawnIo := False;
  StopRunningApp();
  if not UninstallSilent then
    if MsgBox('Also remove PawnIO? Other apps may use it.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      RemovePawnIo := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningApp();
    RemoveStartupEntries();
    if RemovePawnIo then
      Exec(ExpandConstant('{app}\DualLcd.Helper.exe'), '--remove-pawnio --pipe-none', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
