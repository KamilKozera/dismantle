; Dismantle installer (Inno Setup 6.3+).
; Built by build/package.ps1, which passes the version and the folder with the published app:
;   ISCC.exe /DAppVersion=1.0.0 /DPublishDir=...\artifacts\Dismantle /DRepoRoot=... /Oartifacts build\installer.iss
;
; The wizard asks: install for me only (no administrator rights, %LOCALAPPDATA%\Programs\Dismantle)
; or for all users (administrator rights, Program Files). Start menu shortcut, optional desktop shortcut,
; autostart and PATH entry, uninstall from Windows Settings.
; User settings (%APPDATA%\Dismantle) are kept after uninstalling.

#ifndef AppVersion
  #define AppVersion "1.0.3"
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
AppPublisher=Kamil Kozera
AppPublisherURL=https://dismantle-app.github.io/
AppSupportURL=https://github.com/dismantle-app/dismantle-windows/issues
AppCopyright=Copyright 2026 Kamil Kozera
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
; "Install for me only" or "Install for all users" (the second one asks for administrator rights).
PrivilegesRequiredOverridesAllowed=dialog commandline
; Autostart, PATH and the first-start language are per user (HKCU, %APPDATA%) also in the all-users mode.
UsedUserAreasWarning=no
OutputBaseFilename=Dismantle-{#AppVersion}-setup
; Free for personal and noncommercial use: the wizard shows the license and asks to accept it.
LicenseFile={#RepoRoot}\LICENSE
SetupIconFile={#RepoRoot}\src\Dismantle\Assets\Dismantle.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; English is the default; the other languages can still be chosen in the first dialog.
LanguageDetectionMethod=none
ShowLanguageDialog=yes
; A running Dismantle is closed by the [Code] section below (politely first).
CloseApplications=no
; The optional "Add to PATH" task changes the user's PATH: tell running programs to reload it.
ChangesEnvironment=yes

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
english.AddToPath=Add to PATH (type "dismantle" in any terminal)
english.NeedsAllUsers=Installing into Program Files needs administrator rights.%n%nKeep the suggested folder, or start the installer again and choose to install for all users.
polish.DesktopIcon=Skrót na pulpicie
polish.AutoStart=Uruchamiaj Dismantle razem z Windowsem
polish.Extra=Dodatkowo:
polish.LaunchNow=Uruchom Dismantle i pokaż krótki samouczek
polish.LaunchOnly=Uruchom Dismantle
polish.AddToPath=Dodaj do PATH (polecenie "dismantle" w każdym terminalu)
polish.NeedsAllUsers=Instalacja w Program Files wymaga uprawnień administratora.%n%nZostaw proponowany folder albo uruchom instalator jeszcze raz i wybierz instalację dla wszystkich użytkowników.
german.DesktopIcon=Verknüpfung auf dem Desktop
german.AutoStart=Dismantle mit Windows starten
german.Extra=Zusätzliche Optionen:
german.LaunchNow=Dismantle starten und die kurze Einführung zeigen
german.LaunchOnly=Dismantle starten
german.AddToPath=Zu PATH hinzufügen (Befehl "dismantle" in jedem Terminal)
german.NeedsAllUsers=Für die Installation unter „Programme“ sind Administratorrechte nötig.%n%nBehalte den vorgeschlagenen Ordner oder starte das Setup erneut und wähle die Installation für alle Benutzer.
french.DesktopIcon=Raccourci sur le bureau
french.AutoStart=Lancer Dismantle avec Windows
french.Extra=Options supplémentaires :
french.LaunchNow=Lancer Dismantle et afficher la visite guidée
french.LaunchOnly=Lancer Dismantle
french.AddToPath=Ajouter au PATH (commande « dismantle » dans tout terminal)
french.NeedsAllUsers=L’installation dans Program Files nécessite des droits d’administrateur.%n%nGardez le dossier proposé ou relancez l’installation et choisissez de l’installer pour tous les utilisateurs.
spanish.DesktopIcon=Acceso directo en el escritorio
spanish.AutoStart=Iniciar Dismantle con Windows
spanish.Extra=Opciones adicionales:
spanish.LaunchNow=Abrir Dismantle y mostrar el recorrido rápido
spanish.LaunchOnly=Abrir Dismantle
spanish.AddToPath=Añadir al PATH (comando "dismantle" en cualquier terminal)
spanish.NeedsAllUsers=Instalar en Archivos de programa requiere permisos de administrador.%n%nMantén la carpeta propuesta o vuelve a abrir el instalador y elige instalar para todos los usuarios.
italian.DesktopIcon=Collegamento sul desktop
italian.AutoStart=Avvia Dismantle con Windows
italian.Extra=Opzioni aggiuntive:
italian.LaunchNow=Avvia Dismantle e mostra la breve guida
italian.LaunchOnly=Avvia Dismantle
italian.AddToPath=Aggiungi al PATH (comando "dismantle" in ogni terminale)
italian.NeedsAllUsers=L’installazione in Programmi richiede i diritti di amministratore.%n%nMantieni la cartella proposta oppure riavvia il programma di installazione e scegli l’installazione per tutti gli utenti.
russian.DesktopIcon=Ярлык на рабочем столе
russian.AutoStart=Запускать Dismantle вместе с Windows
russian.Extra=Дополнительно:
russian.LaunchNow=Запустить Dismantle и показать краткое знакомство
russian.LaunchOnly=Запустить Dismantle
russian.AddToPath=Добавить в PATH (команда dismantle в любом терминале)
russian.NeedsAllUsers=Для установки в Program Files нужны права администратора.%n%nОставьте предложенную папку или запустите установщик снова и выберите установку для всех пользователей.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Extra}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:Extra}"
Name: "addtopath"; Description: "{cm:AddToPath}"; GroupDescription: "{cm:Extra}"; Flags: unchecked

[InstallDelete]
; An update replaces the app's own files (libraries of the previous version could otherwise linger).
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\{#AppExe}"
Type: files; Name: "{app}\Dismantle.com"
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
; runasoriginaluser: after an all-users (administrator) install, Dismantle still runs as the normal user.
Filename: "{app}\{#AppExe}"; Parameters: "--tour"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: not HasSettings
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchOnly}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: HasSettings

[Code]
#include "userpath.iss"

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

{ "Install for me only" has no rights to Program Files: say so on the folder page instead of failing later with "Access denied". }
function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dir: String;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and not IsAdminInstallMode() then
  begin
    Dir := AddBackslash(Lowercase(WizardDirValue()));
    if (Pos(AddBackslash(Lowercase(ExpandConstant('{commonpf64}'))), Dir) = 1) or
       (Pos(AddBackslash(Lowercase(ExpandConstant('{commonpf32}'))), Dir) = 1) then
    begin
      MsgBox(CustomMessage('NeedsAllUsers'), mbInformation, MB_OK);
      Result := False;
    end;
  end;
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
    { Dismantle.com (console version) in PATH: added when the task is chosen, removed when it is unticked on update. }
    if WizardIsTaskSelected('addtopath') then
      AddToUserPath('Environment', ExpandConstant('{app}'))
    else
      RemoveFromUserPath('Environment', ExpandConstant('{app}'));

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
    RemoveFromUserPath('Environment', ExpandConstant('{app}'));
  if CurUninstallStep = usPostUninstall then
    if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}', Value) then
      if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Value)) > 0 then
        RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}');
end;
