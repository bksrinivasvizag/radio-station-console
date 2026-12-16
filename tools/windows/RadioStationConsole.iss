; Radio Station Console: the Windows Setup (Inno Setup 6).
; Installs for the current user (no administrator rights) into %LOCALAPPDATA%\Programs\Radio Station Console — the same
; folder tools\Update-Install.ps1 uses — with a Start menu shortcut, an optional desktop shortcut and an entry in
; Settings › Apps with Uninstall. The user's data in %APPDATA%\RadioPlayer is never touched, also not by Uninstall.
;
; Build (after: dotnet publish src\RadioPlayer -c Release -r win-x64 --self-contained true -o out\win):
;   ISCC.exe /DAppVersion=1.0.1 /DSourceDir=..\..\out\win /DOutputDir=..\..\dist tools\windows\RadioStationConsole.iss

#define AppName "Radio Station Console"
#define AppExe "RadioPlayer.exe"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\out\win"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist"
#endif

[Setup]
; the AppId identifies this program for updates and Uninstall: never change it
AppId={{434E9805-CC9D-49FA-916F-F4DDAA8FEE78}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL=https://github.com/bksrinivasvizag/radio-station-console
AppSupportURL=https://github.com/bksrinivasvizag/radio-station-console/issues
AppUpdatesURL=https://github.com/bksrinivasvizag/radio-station-console/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=RadioStationConsole-{#AppVersion}-windows-x64-setup
SetupIconFile=..\..\assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; Setup itself checks that the player is not running (below): it never closes a player that may be on air
CloseApplications=no
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; the uninstall script tools\Update-Install.ps1 leaves in a copy it made: Settings › Apps › Uninstall replaces it
Type: files; Name: "{app}\Uninstall.ps1"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; the same shortcut names tools\Update-Install.ps1 makes, so an existing copy gets no second shortcut
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; the player's own update (Settings › Updates › Install now): it opens again by itself
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Flags: nowait; Check: HasParam('/RESTART')

[Code]
{ True when RadioPlayer.exe runs for any user of this PC (tasklist + find: find exits with 0 when it finds the name). }
function PlayerRunning(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{cmd}'),
    '/C tasklist /FI "IMAGENAME eq {#AppExe}" /NH | find /I "{#AppExe}" >nul',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

{ True when Setup was started with this switch (the player's own update passes /UPDATE, and /RESTART for Install now). }
function HasParam(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then Result := True;
end;

{ The player's own update starts Setup as it closes: wait up to two minutes for it to be gone. }
procedure WaitForPlayer();
var
  I: Integer;
begin
  I := 0;
  while PlayerRunning() and (I < 240) do
  begin
    Sleep(500);
    I := I + 1;
  end;
end;

function InitializeSetup(): Boolean;
begin
  if HasParam('/UPDATE') then WaitForPlayer();
  Result := not PlayerRunning();
  if not Result then
    SuppressibleMsgBox('{#AppName} is running. Close it first (it may ask for the exit code), then run Setup again.' + #13#10#13#10 +
      'Nothing was changed.', mbError, MB_OK, IDOK);
end;

function InitializeUninstall(): Boolean;
begin
  Result := not PlayerRunning();
  if not Result then
    SuppressibleMsgBox('{#AppName} is running. Close it first (it may ask for the exit code), then uninstall again.' + #13#10#13#10 +
      'Nothing was changed.', mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    SuppressibleMsgBox('{#AppName} was removed. Your settings, library and logs in ' + ExpandConstant('{userappdata}') + '\RadioPlayer were kept.',
      mbInformation, MB_OK, IDOK);
end;
