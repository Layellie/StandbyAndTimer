; StandbyAndTimer — Inno Setup installer script
;
; Prerequisites:
;   1) Publish first:
;        dotnet publish StandbyAndTimer\StandbyAndTimer.csproj ^
;          -p:PublishProfile=win-x64
;   2) Install Inno Setup 6:  https://jrsoftware.org/isdl.php
;   3) Compile this script:
;        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\Setup.iss
;
; Output: installer\dist\StandbyAndTimer_Setup_<version>.exe

#define AppName        "StandbyAndTimer"
#ifndef AppVersion
  #define AppVersion   "2.1.0"
#endif
; Numeric part of AppVersion ("2.4.0-beta1" -> "2.4.0") for the file version
; resource, which cannot carry a pre-release suffix (left empty otherwise).
#define NumericVersion Copy(AppVersion, 1, Pos("-", AppVersion + "-") - 1)
#define AppPublisher   "LAYE77IE"
#define AppExeName     "StandbyAndTimer.exe"
#define AutoStartTask  "StandbyAndTimer_AutoStart"
#define SourceDir      "..\StandbyAndTimer\bin\publish\win-x64"

[Setup]
AppId={{A8F3D2B4-1E5C-4A6F-9D2B-8E7C3F5D1A20}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#NumericVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://github.com/Layellie/StandbyAndTimer
AppSupportURL=https://github.com/Layellie/StandbyAndTimer/issues
AppUpdatesURL=https://github.com/Layellie/StandbyAndTimer/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
; The per-user areas below (HKCU settings, %APPDATA% log, %TEMP% installers)
; belong to the account that elevates. The app itself requires elevation
; (app.manifest: requireAdministrator), so it runs as that same account and
; writes exactly there: install, app and uninstall agree on the user.
UsedUserAreasWarning=no
OutputDir=dist
OutputBaseFilename=StandbyAndTimer_Setup_{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
SetupIconFile=..\StandbyAndTimer\app_icon.ico
MinVersion=10.0.19041

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon";  Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart";    Description: "{cm:AutoStartProgram,{#AppName}}"; GroupDescription: "{cm:AutoStartProgramGroupDescription}"; Flags: unchecked

[InstallDelete]
; DLLs of the version being replaced (the app is a folder of files since
; 3.0.9; up to 3.0.8 it was one exe, which the new exe overwrites). Only
; the DLLs next to the exe: a library that a later version no longer ships
; must not stay behind. {app}\updates holds the running installer and is
; left alone.
Type: files; Name: "{app}\*.dll"
; .NET resource folders of languages the app does not speak, shipped by
; 3.0.9 only (since 3.0.10 the publish keeps en and tr). Each holds nothing
; but those resource DLLs.
Type: filesandordirs; Name: "{app}\cs"
Type: filesandordirs; Name: "{app}\de"
Type: filesandordirs; Name: "{app}\es"
Type: filesandordirs; Name: "{app}\fr"
Type: filesandordirs; Name: "{app}\it"
Type: filesandordirs; Name: "{app}\ja"
Type: filesandordirs; Name: "{app}\ko"
Type: filesandordirs; Name: "{app}\pl"
Type: filesandordirs; Name: "{app}\pt-BR"
Type: filesandordirs; Name: "{app}\ru"
Type: filesandordirs; Name: "{app}\zh-Hans"
Type: filesandordirs; Name: "{app}\zh-Hant"

[Files]
; Everything the publish step produced: the exe, its DLLs and the Turkish
; resource folder of the .NET libraries. build-installer.ps1 empties the publish
; folder first, so nothing stale is packed.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
; Mark the per-user settings hive for deletion on uninstall. `dontcreatekey` keeps
; install from creating an empty key; the app writes its own values at runtime.
Root: HKCU; Subkey: "SOFTWARE\StandbyAndTimer"; Flags: dontcreatekey uninsdeletekey

[Icons]
Name: "{group}\{#AppName}";                Filename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}";          Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runascurrentuser

; Register a Task Scheduler "logon" entry if user opted in. Uses the same
; task name the app's AutoStartService writes to, so the in-app toggle and the
; installer toggle stay consistent (no duplicate logon entries).
Filename: "{sys}\schtasks.exe"; \
  Parameters: "/Create /F /SC ONLOGON /RL HIGHEST /TN ""{#AutoStartTask}"" /TR ""\""{app}\{#AppExeName}\"" -hidden"""; \
  Flags: runhidden; Tasks: autostart

[UninstallDelete]
; Log folder (Logger.cs) and installers left by in-app updates (the app
; deletes old ones at start; this catches the last one): {app}\updates
; since 2.4.0, %TEMP% before.
Type: filesandordirs; Name: "{userappdata}\{#AppName}"
Type: filesandordirs; Name: "{app}\updates"
Type: files;          Name: "{localappdata}\Temp\{#AppName}_Setup_*.exe"

[UninstallRun]
; Stop the running app (tray icon) before removing files. /T includes any child
; processes; redirecting to NUL keeps the uninstall log clean if not running.
Filename: "{sys}\taskkill.exe"; \
  Parameters: "/F /IM {#AppExeName} /T"; \
  Flags: runhidden; RunOnceId: "KillRunningApp"
Filename: "{sys}\schtasks.exe"; \
  Parameters: "/Delete /F /TN ""{#AutoStartTask}"""; \
  Flags: runhidden; RunOnceId: "DeleteAutoStartTask"

[Code]
function InitializeSetup(): Boolean;
begin
  Result := True;
end;

// The app's System settings can set GlobalTimerResolutionRequests (HKLM).
// Uninstalling removes it only when the app set it (GlobalTimerSetByApp in
// the app's HKCU key, which [Registry] deletes after this step); a value the
// user had set by hand is left alone. In effect after the next restart.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  SetByApp: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  if RegQueryStringValue(HKCU, 'SOFTWARE\{#AppName}', 'GlobalTimerSetByApp', SetByApp) and (SetByApp = '1') then
    RegDeleteValue(HKLM, 'SYSTEM\CurrentControlSet\Control\Session Manager\kernel', 'GlobalTimerResolutionRequests');
end;
