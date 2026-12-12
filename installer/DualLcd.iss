; Dual LCD per-user installer.
; The executable name must not contain USBLCD (TRCC kills those processes).
; MSIX is not used: Virtual Display Driver and PawnIO are installed outside the package.
; FFmpeg is omitted: MP4/WebM decoding does not call an external ffmpeg.exe.
; WinRing0 is never downloaded or installed.

#define MyAppName "Dual LCD"
#define MyAppExe "DualLcd.exe"
#define MyAppMutex "Local\DualLcd.Instance"
#define MyAppVersion "1.0.0"
#define MyAppId "{{A7B3E1C4-9D2F-4C6A-8E15-2F0B6D9A4C31}"

#define PawnIoUrl "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
#define PawnIoSha "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032"
#define VddUrl "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDriverControl-2.0.1-x64.exe"
#define VddSha "875b905fdc1b4b589f99bf96cdfa31cb3b813e7755738645326cee80e275f1cc"
#define ZadigUrl "https://github.com/pbatard/libwdi/releases/download/v1.5.1/zadig-2.9.exe"
#define ZadigSha "4ecaa95df3da3621486a043aef8b3050b8bafe7c901402871e816229ef82039b"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Dual LCD
DefaultDirName={localappdata}\Programs\Dual LCD
DefaultGroupName={#MyAppName}
OutputDir=..\dist
OutputBaseFilename=DualLcd-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
AppMutex={#MyAppMutex}
CloseApplications=force
UninstallDisplayIcon={app}\{#MyAppExe}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=no
InfoBeforeFile=info-before.txt
SetupLogging=yes

[Types]
Name: "full"; Description: "Recommended"
Name: "custom"; Description: "Choose components"; Flags: iscustom

[Components]
Name: "app"; Description: "Dual LCD application (required)"; Types: full custom; Flags: fixed
Name: "pawnio"; Description: "PawnIO 2.2.0 or newer (recommended for CPU temperature)"; Types: full
Name: "vdd"; Description: "Virtual Display Driver for Wallpaper Engine virtual monitors"; Types: full
Name: "zadig"; Description: "Zadig helper for Trofeo 9.16 / 11.3 inch only (USB 0416:5408)"; Types: custom

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Components: app
Name: "startup"; Description: "Start Dual LCD minimized to the tray when I sign in"; GroupDescription: "Startup:"; Components: app

[Files]
Source: "..\dist\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Components: app
Source: "download-verified.ps1"; Flags: dontcopy
Source: "seed\vdd_settings.xml"; Flags: dontcopy
Source: "seed-vdd.cmd"; Flags: dontcopy
#ifexist "prereqs\PawnIO_setup.exe"
Source: "prereqs\PawnIO_setup.exe"; DestDir: "{tmp}"; Components: pawnio; Flags: deleteafterinstall
#endif
#ifexist "prereqs\VirtualDriverControl-2.0.1-x64.exe"
Source: "prereqs\VirtualDriverControl-2.0.1-x64.exe"; DestDir: "{tmp}"; Components: vdd; Flags: deleteafterinstall
#endif
#ifexist "prereqs\zadig-2.9.exe"
Source: "prereqs\zadig-2.9.exe"; DestDir: "{tmp}"; Components: zadig; Flags: deleteafterinstall
#endif

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "DualLcd"; ValueData: """{app}\{#MyAppExe}"" --startup"; Tasks: startup; Flags: uninsdeletevalue

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Components: app
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon; Components: app

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "Start Dual LCD"; Flags: nowait postinstall skipifsilent; Components: app

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN DualLcdStartup /F"; Flags: runhidden; RunOnceId: "DelTask"

[Code]
var
  ComponentsAdjusted: Boolean;

function VersionAtLeast(const Installed, Minimum: String): Boolean;
var
  Step: Integer;
  InstalledText, MinimumText: String;
  InstalledDot, MinimumDot: Integer;
  InstalledPart, MinimumPart: Integer;
begin
  Result := True;
  InstalledText := Installed;
  MinimumText := Minimum;
  for Step := 1 to 3 do
  begin
    InstalledDot := Pos('.', InstalledText);
    if InstalledDot = 0 then InstalledDot := Length(InstalledText) + 1;
    MinimumDot := Pos('.', MinimumText);
    if MinimumDot = 0 then MinimumDot := Length(MinimumText) + 1;
    InstalledPart := StrToIntDef(Copy(InstalledText, 1, InstalledDot - 1), 0);
    MinimumPart := StrToIntDef(Copy(MinimumText, 1, MinimumDot - 1), 0);
    if InstalledPart > MinimumPart then Exit;
    if InstalledPart < MinimumPart then
    begin
      Result := False;
      Exit;
    end;
    if InstalledDot <= Length(InstalledText) then
      Delete(InstalledText, 1, InstalledDot)
    else
      InstalledText := '';
    if MinimumDot <= Length(MinimumText) then
      Delete(MinimumText, 1, MinimumDot)
    else
      MinimumText := '';
  end;
end;

function PawnIoCurrent: Boolean;
var
  DriverPath, VersionText: String;
begin
  Result := False;
  DriverPath := ExpandConstant('{sys}\drivers\PawnIO.sys');
  if not FileExists(DriverPath) then
    DriverPath := ExpandConstant('{commonpf64}\PawnIO\PawnIO.sys');
  if FileExists(DriverPath) then
  begin
    if GetVersionNumbersString(DriverPath, VersionText) then
    begin
      Result := VersionAtLeast(VersionText, '2.2.0');
      if Result then Exit;
    end;
  end;
  if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO', 'DisplayVersion', VersionText) then
    Result := VersionAtLeast(VersionText, '2.2.0');
end;

function VddInstalled: Boolean;
begin
  Result := DirExists('C:\VirtualDisplayDriver');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpSelectComponents) and (not ComponentsAdjusted) then
  begin
    ComponentsAdjusted := True;
    if PawnIoCurrent then
      WizardSelectComponents('!pawnio')
    else
      WizardSelectComponents('pawnio');
    if VddInstalled then
      WizardSelectComponents('!vdd')
    else
      WizardSelectComponents('vdd');
  end;
end;

function TryExtract(const Name: String): Boolean;
begin
  Result := FileExists(ExpandConstant('{tmp}\') + Name);
  if Result then Exit;
  try
    ExtractTemporaryFile(Name);
    Result := True;
  except
    Result := False;
  end;
end;

function DownloadVerified(const Url, FileName, Sha256: String): String;
var
  ResultCode: Integer;
  Script, Dest: String;
begin
  Result := '';
  ExtractTemporaryFile('download-verified.ps1');
  Script := ExpandConstant('{tmp}\download-verified.ps1');
  Dest := ExpandConstant('{tmp}\') + FileName;
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -ExecutionPolicy Bypass -File "' + Script + '" -Url "' + Url + '" -Destination "' + Dest + '" -Sha256 "' + Sha256 + '"',
    '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
  begin
    MsgBox('Could not start PowerShell to download ' + FileName + '.', mbError, MB_OK);
    Exit;
  end;
  if (ResultCode <> 0) or (not FileExists(Dest)) then
  begin
    MsgBox('Download of ' + FileName + ' failed or the SHA-256 did not match. The Dual LCD application itself is still installed.', mbError, MB_OK);
    Exit;
  end;
  Result := Dest;
end;

procedure InstallPawnIo;
var
  SetupPath: String;
  ResultCode: Integer;
begin
  if not WizardIsComponentSelected('pawnio') then Exit;
  if PawnIoCurrent then Exit;
  if MsgBox('Install the signed PawnIO 2.2.0 driver for CPU temperature?' + #13#10 +
    'Windows will ask for administrator approval. Dual LCD does not install WinRing0. PawnIO is shared and is left in place if you uninstall Dual LCD.',
    mbConfirmation, MB_YESNO) = IDNO then Exit;
  SetupPath := ExpandConstant('{tmp}\PawnIO_setup.exe');
  if not TryExtract('PawnIO_setup.exe') then
    SetupPath := DownloadVerified('{#PawnIoUrl}', 'PawnIO_setup.exe', '{#PawnIoSha}');
  if SetupPath = '' then Exit;
  if not ShellExec('runas', SetupPath, '-install -silent', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    MsgBox('PawnIO setup did not finish (code ' + IntToStr(ResultCode) + ').', mbError, MB_OK);
end;

procedure SeedVirtualDisplay;
var
  ResultCode: Integer;
  Seed, Command: String;
begin
  ExtractTemporaryFile('vdd_settings.xml');
  Seed := ExpandConstant('{tmp}\vdd_settings.xml');
  if MsgBox('Back up any existing vdd_settings.xml and write the Dual LCD modes (PF 360 480x960 and 960x1920, Trofeo 6.86 inch 1280x480 and 2560x960, 9.16 inch 1920x462 and 3840x924, 11.3 inch 1920x440, 1920x400 and 1920x480)? Windows will ask for administrator approval.',
    mbConfirmation, MB_YESNO) = IDNO then Exit;
  ExtractTemporaryFile('seed-vdd.cmd');
  Command := '/c ""' + ExpandConstant('{tmp}\seed-vdd.cmd') + '" "' + Seed + '" "' + ExpandConstant('{app}\vdd-seeded.flag') + '""';
  if not ShellExec('runas', ExpandConstant('{cmd}'), Command, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    MsgBox('Virtual display settings were not written (code ' + IntToStr(ResultCode) + ').', mbError, MB_OK);
end;

procedure InstallVirtualDisplay;
var
  ControlPath: String;
  ResultCode: Integer;
begin
  if not WizardIsComponentSelected('vdd') then Exit;
  if MsgBox('Open the signed Virtual Driver Control app so you can install the Virtual Display Driver?' + #13#10 +
    'Approve the administrator prompt, then choose Download and install inside that app. Dual LCD does not silently install the driver.',
    mbConfirmation, MB_YESNO) = IDNO then Exit;
  ControlPath := ExpandConstant('{tmp}\VirtualDriverControl-2.0.1-x64.exe');
  if not TryExtract('VirtualDriverControl-2.0.1-x64.exe') then
    ControlPath := DownloadVerified('{#VddUrl}', 'VirtualDriverControl-2.0.1-x64.exe', '{#VddSha}');
  if ControlPath = '' then Exit;
  if not ShellExec('runas', ControlPath, '', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    MsgBox('Virtual Driver Control did not finish (code ' + IntToStr(ResultCode) + ').', mbError, MB_OK);
  if VddInstalled or DirExists('C:\VirtualDisplayDriver') then
    SeedVirtualDisplay
  else if MsgBox('Virtual Driver Control closed. Seed the Dual LCD resolutions anyway if the driver folder exists after a manual install?', mbConfirmation, MB_YESNO) = IDYES then
    SeedVirtualDisplay;
end;

procedure LaunchZadig;
var
  ZadigPath: String;
  ResultCode: Integer;
begin
  if not WizardIsComponentSelected('zadig') then Exit;
  if MsgBox('Zadig can bind WinUSB to the Trofeo 9.16 and 11.3 inch panels (USB 0416:5408).' + #13#10 + #13#10 +
    'Do not change 0416:5302 (Trofeo 6.86 inch). That panel uses the inbox HID driver.' + #13#10 +
    'Do not change 33C3 devices (Jungle Leopard). Those use the inbox USB serial driver.' + #13#10 + #13#10 +
    'Launch Zadig now? You choose the device and press Replace Driver yourself. Dual LCD will not swap a driver for you.',
    mbConfirmation, MB_YESNO) = IDNO then Exit;
  ZadigPath := ExpandConstant('{tmp}\zadig-2.9.exe');
  if not TryExtract('zadig-2.9.exe') then
    ZadigPath := DownloadVerified('{#ZadigUrl}', 'zadig-2.9.exe', '{#ZadigSha}');
  if ZadigPath = '' then Exit;
  if not ShellExec('runas', ZadigPath, '', '', SW_SHOW, ewNoWait, ResultCode) then
    MsgBox('Zadig did not launch (code ' + IntToStr(ResultCode) + ').', mbError, MB_OK);
end;

procedure RegisterStartup;
begin
  { Startup is the HKCU Run value named DualLcd. schtasks ONLOGON is not used. }
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RegisterStartup;
    InstallPawnIo;
    InstallVirtualDisplay;
    LaunchZadig;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  DataPath: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  { PawnIO is shared and is not removed. USB drivers are not changed.
    Jungle Leopard Display and TRCC are not closed. }
  if FileExists(ExpandConstant('{app}\vdd-seeded.flag')) then
  begin
    if FileExists('C:\VirtualDisplayDriver\vdd_settings.xml.dual-lcd-backup') then
      ShellExec('runas', ExpandConstant('{cmd}'),
        '/c copy /Y C:\VirtualDisplayDriver\vdd_settings.xml.dual-lcd-backup C:\VirtualDisplayDriver\vdd_settings.xml && del /q C:\VirtualDisplayDriver\vdd_settings.xml.dual-lcd-backup',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode)
    else
      ShellExec('runas', ExpandConstant('{cmd}'),
        '/c del /q C:\VirtualDisplayDriver\vdd_settings.xml',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    DeleteFile(ExpandConstant('{app}\vdd-seeded.flag'));
  end;
  DataPath := ExpandConstant('{localappdata}\DualLcd');
  if DirExists(DataPath) then
  begin
    if MsgBox('Remove Dual LCD profiles and logs in ' + DataPath + '?', mbConfirmation, MB_YESNO) = IDYES then
      DelTree(DataPath, True, True, True);
  end;
end;
