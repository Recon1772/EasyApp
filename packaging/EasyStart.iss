; Inno Setup 6 script for EasyStart (+ EasyFile). Built by packaging\build-release.ps1:
;   ISCC.exe /DAppVersion=2.3.0 /DSourceDir=<folder with both exes> /O<output folder> EasyStart.iss
; Per-machine install into Program Files (admin), so other programs can't swap the exe that Icon Studio runs as
; administrator (POLISH_Security #4). Settings stay per user. An older per-user install is moved over (MoveOldInstall).
; Code signing: build-release.ps1 passes /Seasyappsign=... and /DSign when EASYAPP_SIGN_COMMAND is set.

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<folder with EasyStart.exe and EasyFile.exe>
#endif

[Setup]
; Never change AppId: Windows uses it to find the existing install for upgrades and uninstall.
AppId={{6C1E8F7A-3B52-4E2B-9C0D-5A7F1E2B9D41}
AppName=EasyStart
AppVersion={#AppVersion}
AppVerName=EasyStart {#AppVersion}
AppPublisher=EasyStart
AppPublisherURL=https://github.com/Recon1772/EasyApp
AppSupportURL=https://github.com/Recon1772/EasyApp/issues
AppUpdatesURL=https://github.com/Recon1772/EasyApp/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\EasyStart
DisableDirPage=yes
DefaultGroupName=EasyStart
DisableProgramGroupPage=yes
PrivilegesRequired=admin
; The apps' settings, Icon Studio data and logon task belong to the user who runs setup.
UsedUserAreasWarning=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputBaseFilename=EasyStart-{#AppVersion}-setup
SetupIconFile=..\EasyStart\Assets\EasyStart.ico
UninstallDisplayIcon={app}\EasyStart.exe
UninstallDisplayName=EasyStart
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
#ifdef Sign
SignTool=easyappsign
SignedUninstaller=yes
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Start EasyStart when I sign in to Windows"; GroupDescription: "Options:"

[Files]
Source: "{#SourceDir}\EasyStart.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\EasyFile.exe"; DestDir: "{app}"; Flags: ignoreversion
; Bundled plugins (the user's own plugins live in %APPDATA%\EasyStart\plugins and are never touched).
Source: "{#SourceDir}\plugins\*"; DestDir: "{app}\plugins"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\EasyStart"; Filename: "{app}\EasyStart.exe"
Name: "{autoprograms}\EasyFile"; Filename: "{app}\EasyFile.exe"

[Run]
Filename: "{app}\EasyStart.exe"; Description: "Start EasyStart now"; Flags: postinstall nowait skipifsilent runasoriginaluser

[InstallDelete]
; Shortcuts of an older per-user install (setup used to put them in the user's own Start menu).
Type: files; Name: "{userprograms}\NothingStart.lnk"
Type: files; Name: "{userprograms}\NothingFiles.lnk"
; Before the rename (NothingStart -> EasyStart, NothingFiles -> EasyFile): the old exes and shortcuts.
; Settings, registry entries and the logon task move when EasyStart or EasyFile first starts (RenameMigration).
Type: files; Name: "{app}\NothingStart.exe"
Type: files; Name: "{app}\NothingFiles.exe"
Type: files; Name: "{autoprograms}\NothingStart.lnk"
Type: files; Name: "{autoprograms}\NothingFiles.lnk"
Type: files; Name: "{userprograms}\NothingStart (safe mode).lnk"

[UninstallDelete]
; Things the apps create next to themselves or in the Start menu (not user data).
Type: filesandordirs; Name: "{localappdata}\EasyStart\IconCache"
Type: filesandordirs; Name: "{localappdata}\NothingStart\IconCache"
Type: files; Name: "{userprograms}\EasyStart (safe mode).lnk"

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\';
  DotNetPage = 'https://dotnet.microsoft.com/download/dotnet/10.0';

var
  KeepIconStudio: Boolean;

function HasDesktopRuntime10: Boolean;
var
  F: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), F);
  if Result then FindClose(F);
end;

function InitializeSetup: Boolean;
var
  Code: Integer;
begin
  Result := True;
  if not HasDesktopRuntime10 and not WizardSilent then
    if MsgBox('EasyStart needs the .NET 10 Desktop Runtime (x64), which is not installed.' + #13#10#13#10 +
              'Open the download page now? Setup will continue; install the runtime before starting EasyStart.',
              mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', DotNetPage, '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

{ Ask a running copy to close itself (graceful: removes the keyboard hook and saves notes). }
procedure ExitRunning(const Exe: String);
var
  Code: Integer;
begin
  if FileExists(Exe) then
  begin
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(1500);
  end;
end;

function OldDir: String;
begin
  Result := ExpandConstant('{localappdata}\NothingStart');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  ExitRunning(ExpandConstant('{app}\EasyStart.exe'));
  ExitRunning(ExpandConstant('{app}\EasyFile.exe'));
  { Before the rename the apps were NothingStart.exe and NothingFiles.exe (an upgrade replaces them). }
  ExitRunning(ExpandConstant('{app}\NothingStart.exe'));
  ExitRunning(ExpandConstant('{app}\NothingFiles.exe'));
  ExitRunning(OldDir + '\NothingStart.exe');
  ExitRunning(OldDir + '\NothingFiles.exe');
  Result := '';
end;

function Schtasks(const Args: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\schtasks.exe'), Args, '', SW_HIDE, ewWaitUntilTerminated, Result) then Result := -1;
end;

function XmlEscape(const S: String): String;
begin
  Result := S;
  StringChangeEx(Result, '&', '&amp;', True);
  StringChangeEx(Result, '<', '&lt;', True);
  StringChangeEx(Result, '>', '&gt;', True);
end;

{ Same logon task as install.ps1 and Settings > Start at login (normal priority, no battery limits). }
procedure CreateLogonTask;
var
  User, Xml, XmlFile: String;
begin
  User := XmlEscape(GetEnv('USERDOMAIN') + '\' + GetUserNameString);
  { schtasks reads UTF-8 only without a BOM and without an <?xml ... encoding?> line (checked on Windows 11). }
  Xml :=
    '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">' +
    '<RegistrationInfo><Description>Starts EasyStart (Start menu companion) at logon.</Description></RegistrationInfo>' +
    '<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>' + User + '</UserId><Delay>PT3S</Delay></LogonTrigger></Triggers>' +
    '<Principals><Principal id="Author"><UserId>' + User + '</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>' +
    '<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>' +
    '<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>' +
    '<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings><AllowStartOnDemand>true</AllowStartOnDemand>' +
    '<Enabled>true</Enabled><Hidden>false</Hidden><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>' +
    '<Actions Context="Author"><Exec><Command>' + XmlEscape(ExpandConstant('{app}\EasyStart.exe')) + '</Command></Exec></Actions></Task>';
  XmlFile := ExpandConstant('{tmp}\EasyStart-task.xml');
  SaveStringsToUTF8FileWithoutBOM(XmlFile, [Xml], False);
  if Schtasks('/create /tn "EasyStart" /xml "' + XmlFile + '" /f') <> 0 then
    Log('Could not create the EasyStart logon task.');
end;

{ Points an HKCU command that starts the old per-user copy at this install instead. }
procedure Repoint(const Key, Name: String);
var
  Value: String;
begin
  if RegQueryStringValue(HKCU, Key, Name, Value) and (Pos(Lowercase(OldDir + '\'), Lowercase(Value)) > 0) then
  begin
    StringChangeEx(Value, OldDir + '\', ExpandConstant('{app}\'), True);
    RegWriteStringValue(HKCU, Key, Name, Value);
  end;
end;

{ Before 3.0 setup installed per user into %LOCALAPPDATA%\NothingStart. Remove those program files and its
  Installed-apps entry, keep the data there (Icon Studio backups, icon cache), and move links/menus to this copy.
  Its own uninstaller is not run: that would also put back every Icon Studio icon. }
procedure MoveOldInstall;
var
  Classes: String;
begin
  if not FileExists(OldDir + '\NothingStart.exe') and not FileExists(OldDir + '\unins000.exe') then Exit;
  DeleteFile(OldDir + '\NothingStart.exe');
  DeleteFile(OldDir + '\NothingFiles.exe');
  DeleteFile(OldDir + '\unins000.exe');
  DeleteFile(OldDir + '\unins000.dat');
  DeleteFile(OldDir + '\uninstall.ps1');
  DelTree(OldDir + '\plugins', True, True, True);
  RegDeleteKeyIncludingSubkeys(HKCU, UninstallKey + '{6C1E8F7A-3B52-4E2B-9C0D-5A7F1E2B9D41}_is1');
  Classes := 'Software\Classes\';
  Repoint(Classes + 'Directory\shell\EasyFile\command', '');
  Repoint(Classes + 'Directory\Background\shell\EasyFile\command', '');
  Repoint(Classes + 'Drive\shell\EasyFile\command', '');
  Repoint(Classes + 'easystart\shell\open\command', '');
  Repoint(Classes + 'easyfile\shell\open\command', '');
  Repoint('Software\Microsoft\Windows\CurrentVersion\Run', 'EasyFile');
  Log('Moved the old per-user install from ' + OldDir);
end;

{ The logon task from before the rename, if it starts this install. Left alone, the app would later turn it into an
  EasyStart task, even when "Start EasyStart when I sign in" was just unticked here. }
procedure DeleteOldLogonTask;
var
  XmlFile, S: String;
  Xml: AnsiString;
  Code: Integer;
begin
  XmlFile := ExpandConstant('{tmp}\old-task.xml');
  if Exec(ExpandConstant('{cmd}'), '/d /c ""' + ExpandConstant('{sys}\schtasks.exe') + '" /query /tn "NothingStart" /xml > "' + XmlFile + '""',
          '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) and LoadStringFromFile(XmlFile, Xml) then
  begin
    S := String(Xml);
    StringChangeEx(S, #0, '', True); { schtasks output may be UTF-16 }
    S := Lowercase(S);
    if (Pos(Lowercase(ExpandConstant('{app}\NothingStart.exe')), S) > 0) or (Pos(Lowercase(OldDir + '\NothingStart.exe'), S) > 0) then
      Schtasks('/delete /tn "NothingStart" /f');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    MoveOldInstall;
    DeleteOldLogonTask;
    if WizardIsTaskSelected('startup') then CreateLogonTask
    else Schtasks('/delete /tn "EasyStart" /f');
    { install.ps1 wrote its own Installed-apps entry; this installer's entry replaces it. }
    RegDeleteKeyIncludingSubkeys(HKCU, UninstallKey + 'EasyStart');
  end;
end;

{ ---- uninstall ---- }

function IconStudioHasPatches(const Dir: String): Boolean;
var
  Text: AnsiString;
begin
  Result := LoadStringFromFile(Dir + '\backups.json', Text) and (Pos('"Id"', String(Text)) > 0);
end;

{ True when Text points into this install's folder (Files inside EasyStart registers EasyStart.exe), so a
  separate EasyFile install keeps its own entries. schtasks output may be UTF-16, so zero bytes are dropped. }
function IsOurFiles(const Text: String): Boolean;
var
  S: String;
begin
  S := Text;
  StringChangeEx(S, #0, '', True);
  Result := Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(S)) > 0;
end;

procedure DeleteKeyIfOurs(const Key: String);
var
  Cmd: String;
begin
  if RegQueryStringValue(HKCU, Key + '\command', '', Cmd) and IsOurFiles(Cmd) then
    RegDeleteKeyIncludingSubkeys(HKCU, Key);
end;

{ One app pair's integrations: StartName/FilesName are the logon task and key names, the schemes the link names. }
procedure RemoveIntegrations(const StartName, FilesName, StartScheme, FilesScheme: String; Warn: Boolean);
var
  Classes, Value, XmlFile: String;
  Xml: AnsiString;
  Code: Integer;
begin
  { The Start app's logon task. An elevated one (made by a version before 2.13.0) needs admin to delete. }
  if Schtasks('/delete /tn "' + StartName + '" /f') <> 0 then
    if Schtasks('/query /tn "' + StartName + '"') = 0 then
      if Warn and not UninstallSilent then
        MsgBox('The ' + StartName + ' logon task runs as administrator and could not be removed.' + #13#10 +
               'Delete "' + StartName + '" in Task Scheduler.', mbInformation, MB_OK);
  { The file manager's own "start at login" task, only if it starts this copy. }
  XmlFile := ExpandConstant('{tmp}\nf-task.xml');
  if Exec(ExpandConstant('{cmd}'), '/c ""' + ExpandConstant('{sys}\schtasks.exe') + '" /query /tn "' + FilesName + '" /xml > "' + XmlFile + '""',
          '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) and LoadStringFromFile(XmlFile, Xml)
     and IsOurFiles(String(Xml)) then
    Schtasks('/delete /tn "' + FilesName + '" /f');
  { "Open in ..." context-menu entries and Run value (Settings > Windows integration). }
  Classes := 'Software\Classes\';
  DeleteKeyIfOurs(Classes + 'Directory\shell\' + FilesName);
  DeleteKeyIfOurs(Classes + 'Directory\Background\shell\' + FilesName);
  DeleteKeyIfOurs(Classes + 'Drive\shell\' + FilesName);
  { Links (Settings > Plugins), only if they start this copy. }
  if RegQueryStringValue(HKCU, Classes + StartScheme + '\shell\open\command', '', Value) and IsOurFiles(Value) then
    RegDeleteKeyIncludingSubkeys(HKCU, Classes + StartScheme);
  if RegQueryStringValue(HKCU, Classes + FilesScheme + '\shell\open\command', '', Value) and IsOurFiles(Value) then
    RegDeleteKeyIncludingSubkeys(HKCU, Classes + FilesScheme);
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', FilesName, Value) and IsOurFiles(Value) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', FilesName);
end;

procedure RemoveAppIntegrations;
begin
  RemoveIntegrations('EasyStart', 'EasyFile', 'easystart', 'easyfile', True);
  { Left from before the rename when EasyStart/EasyFile never started after the update. }
  RemoveIntegrations('NothingStart', 'NothingFiles', 'nothingstart', 'nothingfiles', False);
end;

procedure RestoreIconStudio;
var
  Code: Integer;
  IconDir, PreviousDir, LegacyDir: String;
begin
  IconDir := ExpandConstant('{localappdata}\EasyStart\IconStudio');
  { Before the rename: the backup list moves out of here on first use, the .ico files of older patches stay. }
  PreviousDir := ExpandConstant('{localappdata}\NothingStart\IconStudio');
  LegacyDir := ExpandConstant('{localappdata}\Win11IconStudio');
  KeepIconStudio := False;
  if IconStudioHasPatches(IconDir) or IconStudioHasPatches(PreviousDir) or IconStudioHasPatches(LegacyDir) then
  begin
    { Icons changed with Icon Studio point at .ico files in these folders: put the originals back first.
      --iconstudio-restore-all moves a list left in PreviousDir first, so it restores those too. }
    if not Exec(ExpandConstant('{app}\EasyStart.exe'), '--iconstudio-restore-all', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    begin
      KeepIconStudio := True;
      if not UninstallSilent then
        MsgBox('Some icons changed with Icon Studio could not be restored. Their backups are kept in' + #13#10 +
               IconDir + #13#10 + 'Reinstall EasyStart and use Icon Studio to restore them.', mbInformation, MB_OK);
    end;
  end;
  if not KeepIconStudio then
  begin
    DelTree(IconDir, True, True, True);
    DelTree(PreviousDir, True, True, True);
    RemoveDir(ExpandConstant('{localappdata}\NothingStart'));
    { Older versions wrote this marker name when they took over the Win11IconStudio list. }
    if FileExists(LegacyDir + '\backups.json.migrated-to-NothingStart') or FileExists(LegacyDir + '\backups.json.migrated-to-EasyStart') then
      DelTree(LegacyDir, True, True, True);
  end;
end;

procedure RemoveUserData;
var
  Data, Notes, Backup: String;
begin
  Data := ExpandConstant('{userappdata}\EasyStart');
  Notes := Data + '\notes.txt';
  if FileExists(Notes) then
  begin
    Backup := ExpandConstant('{userdocs}\EasyStart-notes-backup.txt');
    FileCopy(Notes, Backup, False);
  end;
  DelTree(Data, True, True, True);
  DelTree(ExpandConstant('{userappdata}\EasyFile'), True, True, True);
  { Both apps' rolling logs (EasyApp.Common.AppLog) and the rename marker. }
  DelTree(ExpandConstant('{localappdata}\EasyApp'), True, True, True);
  { Left from before the rename if the apps never started after the update. }
  DelTree(ExpandConstant('{userappdata}\NothingStart'), True, True, True);
  DelTree(ExpandConstant('{userappdata}\NothingFiles'), True, True, True);
  DelTree(ExpandConstant('{localappdata}\Nothing'), True, True, True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    ExitRunning(ExpandConstant('{app}\EasyStart.exe'));
    ExitRunning(ExpandConstant('{app}\EasyFile.exe'));
    { Undo "default file manager" exactly (from its backup), if this copy is the one that set it. }
    if FileExists(ExpandConstant('{app}\EasyFile.exe')) then
      Exec(ExpandConstant('{app}\EasyFile.exe'), '--restore-explorer --quiet --if-mine', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    RemoveAppIntegrations;
    RestoreIconStudio;
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    { Silent uninstalls (winget) always keep settings. }
    if not UninstallSilent then
      if MsgBox('Also delete your EasyStart and EasyFile settings, notes, clipboard history and logs?' + #13#10#13#10 +
                ExpandConstant('{userappdata}\EasyStart') + #13#10 + ExpandConstant('{userappdata}\EasyFile') + #13#10 +
                ExpandConstant('{localappdata}\EasyApp') + #13#10#13#10 +
                'Choose No to keep them for a later reinstall. Your quick notes are copied to Documents first.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        RemoveUserData;
  end;
end;
