; Dismantle installer (Inno Setup 6.3+).
; Built by build/package.ps1, which passes the version and the folder with the published app:
;   ISCC.exe /DAppVersion=1.0.0 /DPublishDir=...\artifacts\Dismantle /DRepoRoot=... /Oartifacts build\installer.iss
;
; Per-user install without administrator rights (%LOCALAPPDATA%\Programs\Dismantle),
; Start menu shortcut, optional desktop shortcut and autostart, uninstall from Windows Settings.
; User settings (%APPDATA%\Dismantle) are kept after uninstalling.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef RepoRoot
  #define RepoRoot ".."
#endif
#ifndef PublishDir
  #define PublishDir RepoRoot + "\artifacts\Dismantle"
#endif

#define AppName "Dismantle"
#define AppExe "Dismantle.exe"
#define InstanceMutex "Local\Dismantle-7f3c2a1e-single-instance"
#define QuitEvent "Local\Dismantle-7f3c2a1e-quit"

[Setup]
AppId={{8F3B6C2E-5A1D-4C7E-9B2F-1D6E4A9C3B71}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
OutputBaseFilename=Dismantle-{#AppVersion}-setup
SetupIconFile={#RepoRoot}\src\Dismantle\Assets\Dismantle.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
ShowLanguageDialog=auto
; A running Dismantle is closed by the [Code] section below (politely first).
CloseApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.DesktopIcon=Desktop shortcut
english.AutoStart=Start Dismantle with Windows
english.Extra=Additional options:
english.LaunchNow=Launch Dismantle and show the quick tour
english.LaunchOnly=Launch Dismantle
polish.DesktopIcon=Skrót na pulpicie
polish.AutoStart=Uruchamiaj Dismantle razem z Windowsem
polish.Extra=Dodatkowo:
polish.LaunchNow=Uruchom Dismantle i pokaż krótki samouczek
polish.LaunchOnly=Uruchom Dismantle
german.DesktopIcon=Verknüpfung auf dem Desktop
german.AutoStart=Dismantle mit Windows starten
german.Extra=Zusätzliche Optionen:
german.LaunchNow=Dismantle starten und die kurze Einführung zeigen
german.LaunchOnly=Dismantle starten
french.DesktopIcon=Raccourci sur le bureau
french.AutoStart=Lancer Dismantle avec Windows
french.Extra=Options supplémentaires :
french.LaunchNow=Lancer Dismantle et afficher la visite guidée
french.LaunchOnly=Lancer Dismantle
spanish.DesktopIcon=Acceso directo en el escritorio
spanish.AutoStart=Iniciar Dismantle con Windows
spanish.Extra=Opciones adicionales:
spanish.LaunchNow=Abrir Dismantle y mostrar el recorrido rápido
spanish.LaunchOnly=Abrir Dismantle
italian.DesktopIcon=Collegamento sul desktop
italian.AutoStart=Avvia Dismantle con Windows
italian.Extra=Opzioni aggiuntive:
italian.LaunchNow=Avvia Dismantle e mostra la breve guida
italian.LaunchOnly=Avvia Dismantle
russian.DesktopIcon=Ярлык на рабочем столе
russian.AutoStart=Запускать Dismantle вместе с Windows
russian.Extra=Дополнительно:
russian.LaunchNow=Запустить Dismantle и показать краткое знакомство
russian.LaunchOnly=Запустить Dismantle

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Extra}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:Extra}"

[InstallDelete]
; An update replaces the app's own files (libraries of the previous version could otherwise linger).
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\{#AppExe}"
Type: filesandordirs; Name: "{app}\de"
Type: filesandordirs; Name: "{app}\es"
Type: filesandordirs; Name: "{app}\fr"
Type: filesandordirs; Name: "{app}\it"
Type: filesandordirs; Name: "{app}\pl"
Type: filesandordirs; Name: "{app}\ru"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The same value the "Start with Windows" option in the app writes.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"""; Tasks: autostart; Flags: uninsdeletevalue

[Run]
; First installation: start with the quick tour. Update (settings already exist): just start.
Filename: "{app}\{#AppExe}"; Parameters: "--tour"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent; Check: not HasSettings
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchOnly}"; Flags: nowait postinstall skipifsilent; Check: HasSettings

[Code]
const
  EVENT_MODIFY_STATE = $0002;

function OpenEvent(dwDesiredAccess: Cardinal; bInheritHandle: Cardinal; lpName: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(hEvent: THandle): Cardinal;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Cardinal;
  external 'CloseHandle@kernel32.dll stdcall';

{ Ask a running Dismantle to quit (it saves its settings), wait up to 4 s, then force it. }
procedure CloseRunningDismantle();
var
  Handle: THandle;
  I, ResultCode: Integer;
begin
  if not CheckForMutexes('{#InstanceMutex}') then Exit;
  Handle := OpenEvent(EVENT_MODIFY_STATE, 0, '{#QuitEvent}');
  if Handle <> 0 then
  begin
    SetEvent(Handle);
    CloseHandle(Handle);
    for I := 1 to 40 do
    begin
      if not CheckForMutexes('{#InstanceMutex}') then Break;
      Sleep(100);
    end;
  end;
  if CheckForMutexes('{#InstanceMutex}') then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

{ Dismantle has been used on this PC before (its settings exist). }
function HasSettings(): Boolean;
begin
  Result := FileExists(ExpandConstant('{userappdata}\Dismantle\config.json'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningDismantle();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningDismantle();
  Result := True;
end;

{ The language picked in the installer becomes the app's language on first start. }
function LanguageCode(): String;
begin
  case ActiveLanguage() of
    'polish': Result := 'pl';
    'german': Result := 'de';
    'french': Result := 'fr';
    'spanish': Result := 'es';
    'italian': Result := 'it';
    'russian': Result := 'ru';
  else
    Result := 'en';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  SettingsDir: String;
begin
  if CurStep = ssPostInstall then
  begin
    SettingsDir := ExpandConstant('{userappdata}\{#AppName}');
    if not FileExists(SettingsDir + '\config.json') then
    begin
      ForceDirectories(SettingsDir);
      SaveStringToFile(SettingsDir + '\install-language.txt', LanguageCode(), False);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  { Autostart may also have been switched on in the app itself - remove it as well,
    but only when it points to this installation (not to a portable copy elsewhere). }
  if CurUninstallStep = usPostUninstall then
    if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}', Value) then
      if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Value)) > 0 then
        RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}');
end;
