#ifndef MyAppVersion
  #define MyAppVersion "0.4.0-dev"
#endif

#ifndef MyNumericVersion
  #define MyNumericVersion "0.4.0.0"
#endif

#ifndef SourceDir
  #define SourceDir "..\artifacts\installer-stage"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

[Setup]
AppId={{8D4E9C2A-6F1B-4B7E-9A3D-5C2F1E8B4A10}}
AppName=Tactus
AppVersion={#MyAppVersion}
AppVerName=Tactus v{#MyAppVersion}
AppPublisher=Zealotch
AppPublisherURL=https://github.com/Zealotch/Tactus
AppSupportURL=https://github.com/Zealotch/Tactus/issues
AppUpdatesURL=https://github.com/Zealotch/Tactus/releases
VersionInfoVersion={#MyNumericVersion}
VersionInfoProductName=Tactus
VersionInfoDescription=Tactus Playtime Tracker Setup
PrivilegesRequired=lowest
DefaultDirName={autopf}\Tactus
UsePreviousAppDir=yes
DefaultGroupName=Tactus
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
SetupIconFile=..\assets\tactus.ico
UninstallDisplayIcon={app}\Tactus.UI.exe
UninstallDisplayName=Tactus
OutputDir={#OutputDir}
OutputBaseFilename=Tactus-v{#MyAppVersion}-win-x64-setup
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked
Name: "autostart"; Description: "Start Tactus &Daemon automatically with Windows"; GroupDescription: "Startup:"; Flags: checkedonce

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{group}\Tactus Daemon.lnk"
Type: files; Name: "{autoprograms}\Tactus\Tactus Daemon.lnk"
Type: files; Name: "{userprograms}\Tactus Daemon.lnk"
Type: files; Name: "{app}\Tactus.Daemon.dll"
Type: files; Name: "{app}\Tactus.Daemon.deps.json"
Type: files; Name: "{app}\Tactus.Daemon.runtimeconfig.json"

[Icons]
Name: "{autoprograms}\Tactus\Tactus"; Filename: "{app}\Tactus.UI.exe"; WorkingDir: "{app}"; Comment: "Tactus Playtime Tracker"
Name: "{autoprograms}\Tactus\Uninstall Tactus"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Tactus"; Filename: "{app}\Tactus.UI.exe"; WorkingDir: "{app}"; Comment: "Tactus Playtime Tracker"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "TactusDaemon"; ValueData: """{app}\Tactus.Daemon.exe"""; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Tactus.UI.exe"; Description: "Launch Tactus"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Tactus.Daemon.exe"; WorkingDir: "{app}"; Flags: nowait skipifnotsilent; Tasks: autostart

[Code]
const
  WM_CLOSE = $0010;
  DotNet10DownloadUrl = 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0';

function HasDotNet10InRegistry(const RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('10.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function HasDotNet10InSharedFolder(): Boolean;
var
  FindRec: TFindRec;
  SearchPattern: String;
begin
  Result := False;
  SearchPattern := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*');
  if FindFirst(SearchPattern, FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function IsDotNet10DesktopRuntimeInstalled(): Boolean;
begin
  Result := HasDotNet10InRegistry(HKLM64) or HasDotNet10InRegistry(HKLM) or HasDotNet10InSharedFolder();
end;

procedure CloseTactusProcessesGracefully();
var
  DaemonHwnd: HWND;
  UiHwnd: HWND;
  Attempt: Integer;
begin
  UiHwnd := FindWindowByWindowName('Tactus');
  if UiHwnd <> 0 then
    PostMessage(UiHwnd, WM_CLOSE, 0, 0);

  DaemonHwnd := FindWindowByClassName('TactusDaemonWindowClass');
  if DaemonHwnd <> 0 then
    PostMessage(DaemonHwnd, WM_CLOSE, 0, 0);

  if (UiHwnd <> 0) or (DaemonHwnd <> 0) then
  begin
    for Attempt := 1 to 50 do
    begin
      Sleep(100);
      if (FindWindowByClassName('TactusDaemonWindowClass') = 0) and (FindWindowByWindowName('Tactus') = 0) then
        Break;
    end;
  end;
end;

procedure SanitizeStalePreviousAppPath();
var
  UninstallKey: String;
  PrevAppPath: String;
begin
  UninstallKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8D4E9C2A-6F1B-4B7E-9A3D-5C2F1E8B4A10}}_is1';
  if RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', PrevAppPath) then
  begin
    if (PrevAppPath = '') or (not DirExists(PrevAppPath)) or (not FileExists(AddBackslash(PrevAppPath) + 'Tactus.UI.exe')) then
    begin
      RegDeleteValue(HKCU, UninstallKey, 'Inno Setup: App Path');
      RegDeleteValue(HKCU, UninstallKey, 'InstallLocation');
    end;
  end;
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
  PromptText: String;
begin
  SanitizeStalePreviousAppPath();
  Result := True;
  if (not IsDotNet10DesktopRuntimeInstalled()) and (not WizardSilent()) then
  begin
    PromptText :=
      'Tactus.UI requires the .NET 10 Desktop Runtime (x64), which was not detected on this PC.' + #13#10 +
      '(Tactus.Daemon runs standalone via Native AOT.)' + #13#10#13#10 +
      'Click Yes to open the official .NET 10 download page and exit setup, or No to continue installing anyway.';

    if MsgBox(PromptText, mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', DotNet10DownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
      Result := False;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseTactusProcessesGracefully();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseTactusProcessesGracefully();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'TactusDaemon');
  end;
end;
