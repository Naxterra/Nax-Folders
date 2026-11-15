#ifndef AppVersion
  #error AppVersion must be defined by the build script
#endif
#ifndef NumericVersion
  #error NumericVersion must be defined by the build script
#endif
#ifndef SourceDir
  #error SourceDir must be defined by the build script
#endif
#ifndef OutputDir
  #error OutputDir must be defined by the build script
#endif
#ifndef InstallerBaseName
  #error InstallerBaseName must be defined by the build script
#endif
#ifndef IconPath
  #error IconPath must be defined by the build script
#endif

#define AppName "Nax-Folders"
#define AppPublisher "Naxterra"
#define AppExeName "Nax-Folders.exe"
#define RunValueName "Nax-Folders"
#define AppUrl "https://github.com/Naxterra/Nax-Folders"

[Setup]
AppId={{937D19BB-432C-4329-99FB-A85DCF89A64C}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
VersionInfoVersion={#NumericVersion}
VersionInfoProductVersion={#NumericVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
; The app works on the user's own desktop only, so it installs per user and never needs administrator rights.
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
; The Explorer module is an x64 DLL. It cannot load into the native Explorer of ARM64 Windows, so only x64 Windows is allowed.
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename={#InstallerBaseName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic
SetupLogging=yes
SetupIconFile={#IconPath}
; The running app is asked to end in PrepareToInstall, so it can give Explorer its icons back first.
CloseApplications=no
UninstallDisplayIcon={app}\{#AppExeName}
; The publish folder holds LICENSE and THIRD-PARTY-NOTICES.txt, so both are installed into {app} as well.
LicenseFile={#SourceDir}\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
english.StartWithWindows=Start Nax-Folders with Windows
german.StartWithWindows=Nax-Folders mit Windows starten
english.LaunchNow=Start Nax-Folders now
german.LaunchNow=Nax-Folders jetzt starten
english.DeleteUserData=Also delete your saved fences, layouts and the log?%n%nChoose No to keep them for a later installation.
german.DeleteUserData=Auch die gespeicherten Bereiche, Anordnungen und das Protokoll löschen?%n%nWählen Sie Nein, um sie für eine spätere Installation zu behalten.
english.CloseFailed=Nax-Folders could not close. Close it from its tray menu and try again.
german.CloseFailed=Nax-Folders konnte nicht beendet werden. Beenden Sie es über das Symbol im Infobereich und versuchen Sie es erneut.

[Tasks]
Name: "autostart"; Description: "{cm:StartWithWindows}"

[InstallDelete]
; Versions up to 0.1.11 shipped separate debug files, which name folders of the build machine. An upgrade removes them.
Type: files; Name: "{app}\*.pdb"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#RunValueName}"; ValueData: """{app}\{#AppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchNow}"; Flags: nowait postinstall skipifsilent

[Code]
// The native Explorer module detaches when the controller ends. Refuse replacement if graceful exit fails.
function StopApp(ExePath: String): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
  if not FileExists(ExePath) then exit;
  ResultCode := 1;
  Result := Exec(ExePath, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := Result and (ResultCode = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  // A clean-up left by an earlier uninstall must not remove the module copies of this installation.
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\RunOnce', '{#RunValueName} cleanup');
  if not StopApp(ExpandConstant('{app}\{#AppExeName}')) then
    Result := CustomMessage('CloseFailed');
end;

function InitializeUninstall(): Boolean;
begin
  Result := StopApp(ExpandConstant('{app}\{#AppExeName}'));
  if not Result then MsgBox(CustomMessage('CloseFailed'), mbError, MB_OK);
end;

// The app runs its Explorer module from copies in %LOCALAPPDATA%\NaxFolders\shell. They are program code, not user data,
// so they always go. The copy Explorer still has loaded stays locked until Explorer restarts; a one-time command at the
// next sign-in removes it then, when nothing loads it any more.
procedure RemoveModuleCopies;
var
  Folder, Parent: String;
begin
  Parent := ExpandConstant('{localappdata}\NaxFolders');
  Folder := Parent + '\shell';
  if not DirExists(Folder) then exit;
  DelTree(Folder, True, True, True);
  // The command names the folder through %LOCALAPPDATA%, which cmd expands once when it runs. A path written into the
  // command itself could contain a % that cmd would expand as well.
  if DirExists(Folder) then
    RegWriteStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\RunOnce', '{#RunValueName} cleanup',
      ExpandConstant('{cmd}') + ' /d /c rd /s /q "%LOCALAPPDATA%\NaxFolders\shell" & rd "%LOCALAPPDATA%\NaxFolders"');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    // The autostart value may also have been set in the app's settings, which the [Registry] entry does not cover.
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#RunValueName}');
    if not UninstallSilent then
      if MsgBox(CustomMessage('DeleteUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(ExpandConstant('{localappdata}\NaxFolders'), True, True, True);
    RemoveModuleCopies;
  end;
end;
