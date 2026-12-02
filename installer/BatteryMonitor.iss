; Battery Monitor installer (Inno Setup 6). Built by build.ps1, which passes
; AppVersion, PublishDir and Arch; the defaults below allow compiling by hand.

#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif
#ifndef Arch
  #define Arch "x64"
#endif

#define AppName "Battery Monitor"
#define AppExe "BatteryMonitor.exe"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#define ApprovedKey "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
#define RunValue "BatteryMonitor"

[Setup]
; Never change AppId: it is how upgrades find the existing install.
AppId={{8C1B0F4E-3E5A-4A1B-9B7D-2D6F5B9A7C31}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=erndip
AppPublisherURL=https://github.com/erndip/Battery-Monitor
AppSupportURL=https://github.com/erndip/Battery-Monitor/issues
VersionInfoVersion={#AppVersion}
; Per-user install: no admin prompt, lands in %LOCALAPPDATA%\Programs.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
UsePreviousTasks=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=BatteryMonitor-Setup-{#AppVersion}-{#Arch}
SetupIconFile=..\src\BatteryMonitor\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
LicenseFile=..\LICENSE
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.17763
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "startup"; Description: "Launch {#AppName} when I sign in to Windows (recommended)"; GroupDescription: "Startup:"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--exit"; Flags: runhidden waituntilterminated; RunOnceId: "ExitApp"

[Code]
procedure CloseRunningApp();
var
  ResultCode: Integer;
  Exe: String;
begin
  // The running copy listens for this and exits after flushing its data.
  Exe := ExpandConstant('{app}\{#AppExe}');
  if FileExists(Exe) then
  begin
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(1500);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningApp();
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    // Same value the app's own "Launch when I sign in" toggle writes, so they stay in sync.
    RegDeleteValue(HKCU, '{#ApprovedKey}', '{#RunValue}');
    if WizardIsTaskSelected('startup') then
      RegWriteStringValue(HKCU, '{#RunKey}', '{#RunValue}', '"' + ExpandConstant('{app}\{#AppExe}') + '" --startup')
    else
      RegDeleteValue(HKCU, '{#RunKey}', '{#RunValue}');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, '{#RunKey}', '{#RunValue}');
    RegDeleteValue(HKCU, '{#ApprovedKey}', '{#RunValue}');

    DataDir := ExpandConstant('{localappdata}\BatteryMonitor');
    if DirExists(DataDir) and not UninstallSilent() then
      if MsgBox('Also delete your battery history and settings?' + #13#10#13#10 + DataDir,
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
