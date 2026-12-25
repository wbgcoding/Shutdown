#ifndef AppVersion
  #error AppVersion is required
#endif
#define AppName "Shutdown"
#define AppGuid "{03870C1B-3769-4707-8325-757EFA963233}"
#define EscapedAppId "{" + AppGuid
#define AppUrl "https://github.com/wbgcoding/Shutdown"
#define AppPublisher "BGCoding"
#define AppCopyright "© 2026 BGCoding"

[Setup]
AppId={#EscapedAppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppCopyright={#AppCopyright}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\Shutdown
DisableDirPage=no
; One shortcut goes straight into the Start menu, no folder of its own (Windows guideline for a single app).
DisableProgramGroupPage=yes
DisableReadyPage=yes
; Installing over an existing folder is always what the user wants (update, repair, portable copy).
DirExistsWarning=no
DisableWelcomePage=no
WizardStyle=modern
WizardImageFile=WizardImage-100.png,WizardImage-125.png,WizardImage-150.png,WizardImage-175.png,WizardImage-200.png,WizardImage-225.png,WizardImage-250.png
WizardSmallImageFile=WizardSmallImage-100.png,WizardSmallImage-125.png,WizardSmallImage-150.png,WizardSmallImage-175.png,WizardSmallImage-200.png,WizardSmallImage-225.png,WizardSmallImage-250.png
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; An update keeps the scope of the installed copy without asking again.
UsePreviousPrivileges=yes
UsePreviousLanguage=yes
ArchitecturesInstallIn64BitMode=x64os or arm64
MinVersion=10.0.18362
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
Compression=lzma2/ultra64
SolidCompression=yes
SetupIconFile=..\src\Shutdown\Assets\Shutdown.ico
UninstallDisplayIcon={app}\Shutdown.exe
; A running copy is asked to close in PrepareToInstall and CloseBeforeUninstall, so no AppMutex prompt.
CloseApplications=yes
CloseApplicationsFilter=Shutdown.exe
RestartApplications=no
RestartIfNeededByRun=no
SetupLogging=yes
UninstallLogging=yes
Uninstallable=IsManagedInstall
CreateUninstallRegKey=IsManagedInstall
OutputDir=..\dist\release
OutputBaseFilename=Shutdown-Setup-{#AppVersion}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "nl"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "zh"; MessagesFile: "ChineseSimplified.isl"

#include "..\dist\installer-messages.iss"

[InstallDelete]
; Older versions put the shortcut into a Start menu folder of its own.
Type: files; Name: "{autoprograms}\Shutdown\Shutdown.lnk"; Check: OwnsOldStartShortcut
Type: dirifempty; Name: "{autoprograms}\Shutdown"; Check: IsManagedInstall

[Files]
Source: "..\dist\Shutdown.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\Shutdown\Assets\Shutdown.ico"; Flags: dontcopy

[Icons]
Name: "{autoprograms}\Shutdown"; Filename: "{app}\Shutdown.exe"; WorkingDir: "{app}"; Check: WantsStartShortcut

[Code]
const
  ShellLinkClass = '{00021401-0000-0000-C000-000000000046}';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppGuid}_is1';
  NotificationKey = 'Software\Classes\AppUserModelId\BGCoding.Shutdown';
  ASFW_ANY = $FFFFFFFF;
  HWND_TOPMOST = -1;
  HWND_NOTOPMOST = -2;
  SWP_NOACTIVATE = $0010;
  SWP_NOMOVE = $0002;
  SWP_NOSIZE = $0001;
  GWL_ID = -12;
  EVENT_MODIFY_STATE = $0002;
  IMAGE_ICON = 1;
  LR_LOADFROMFILE = $0010;
  WM_SETICON = $0080;
  ICON_SMALL = 0;
  ICON_BIG = 1;
  SM_CXICON = 11;
  SM_CXSMICON = 49;
  InstanceMutex = 'Local\BGCoding.Shutdown.Instance';
  QuitEvent = 'Local\BGCoding.Shutdown.Quit';
  RunnerMutex = 'Local\BGCoding.Shutdown.Runner';
  RunnerCancelEvent = 'Local\BGCoding.Shutdown.Runner.Cancel';
  WTS_CURRENT_SESSION = $FFFFFFFF;
  WTSUserName = 5;
  WTSDomainName = 7;
  NameSamCompatible = 2;

type
  // Declared up to the last method that is called.
  IShellLinkW = interface(IUnknown)
    '{000214F9-0000-0000-C000-000000000046}'
    function GetPath(Path: String; Size, FindData: Integer; Flags: Cardinal): HResult;
  end;
  IPersistFile = interface(IUnknown)
    '{0000010B-0000-0000-C000-000000000046}'
    function GetClassID(var ClassId: TGUID): HResult;
    function IsDirty: HResult;
    function Load(FileName: String; Mode: Cardinal): HResult;
  end;

var
  ExistingRoot: Integer;
  RunnerStopped: Boolean;
  OldCopyRemoved: Boolean;
  DesktopSaved, StartSaved: Boolean;
  // The copy whose background process setup ended; it is started again from there when setup stops early.
  EndedRunnerExe: String;
  // The installed copy this setup updates, empty on a first install.
  InstalledExe: String;
  PortableBox: TNewCheckBox;
  ManagedDir, PortableDir: String;
  DeleteAppData: Boolean;
  PreviousWizardOnShow: TNotifyEvent;
  LaunchBox, DesktopBox: TNewCheckBox;
  IconDpi: Cardinal;
  SmallIcon, BigIcon: THandle;

function AllowSetForegroundWindow(ProcessId: Cardinal): Boolean;
  external 'AllowSetForegroundWindow@user32.dll stdcall';
function GetForegroundWindow: HWND;
  external 'GetForegroundWindow@user32.dll stdcall';
function SetForegroundWindow(Window: HWND): Boolean;
  external 'SetForegroundWindow@user32.dll stdcall';
function SetWindowPos(Window, InsertAfter: HWND; X, Y, W, H: Integer; Flags: Cardinal): Boolean;
  external 'SetWindowPos@user32.dll stdcall';
function SetWindowLong(Window: HWND; Index, Value: Integer): Integer;
  external 'SetWindowLongW@user32.dll stdcall';

function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function ProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): Boolean;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';

function WTSQuerySessionInformation(Server: THandle; SessionId: Cardinal; InfoClass: Integer; var Buffer: THandle;
  var Bytes: Cardinal): Boolean;
  external 'WTSQuerySessionInformationW@wtsapi32.dll stdcall';
procedure WTSFreeMemory(Buffer: THandle);
  external 'WTSFreeMemory@wtsapi32.dll stdcall';
function CopyText(Target: String; Source: THandle; Size: Integer): THandle;
  external 'lstrcpynW@kernel32.dll stdcall';
function GetUserNameEx(Format: Integer; Name: String; var Size: Cardinal): Boolean;
  external 'GetUserNameExW@secur32.dll stdcall';
function LoadImage(Instance: THandle; Name: String; ImageType: Cardinal; Width, Height: Integer;
  Flags: Cardinal): THandle;
  external 'LoadImageW@user32.dll stdcall';
function DestroyIcon(Icon: THandle): Boolean;
  external 'DestroyIcon@user32.dll stdcall';
function GetDpiForWindow(Window: HWND): Cardinal;
  external 'GetDpiForWindow@user32.dll stdcall';
function GetSystemMetricsForDpi(Index: Integer; Dpi: Cardinal): Integer;
  external 'GetSystemMetricsForDpi@user32.dll stdcall';

function SetWindowIcon(Window: HWND; Kind, Size: Integer; const Path: String; Previous: THandle): THandle;
begin
  Result := LoadImage(0, Path, IMAGE_ICON, Size, Size, LR_LOADFROMFILE);
  if Result = 0 then
  begin
    Result := Previous;
    Exit;
  end;
  SendMessage(Window, WM_SETICON, Kind, Result);
  if Previous <> 0 then
    DestroyIcon(Previous);
end;

// Windows scales the stock title bar icon up from 16 px, which blurs it above 100 %; pick the matching frame instead.
procedure SetSharpIcon;
var
  Window: HWND;
  Dpi: Cardinal;
  Path: String;
begin
  Window := WizardForm.Handle;
  Dpi := GetDpiForWindow(Window);
  if (Dpi = 0) or (Dpi = IconDpi) then
    Exit;
  IconDpi := Dpi;
  Path := ExpandConstant('{tmp}\Shutdown.ico');
  if not FileExists(Path) then
    ExtractTemporaryFile('Shutdown.ico');
  SmallIcon := SetWindowIcon(Window, ICON_SMALL, GetSystemMetricsForDpi(SM_CXSMICON, Dpi), Path, SmallIcon);
  BigIcon := SetWindowIcon(Window, ICON_BIG, GetSystemMetricsForDpi(SM_CXICON, Dpi), Path, BigIcon);
end;

procedure RaiseWizard;
var
  Window: HWND;
  Attempt: Integer;
begin
  if WizardSilent then
    Exit;
  SetSharpIcon;
  Window := WizardForm.Handle;
  for Attempt := 1 to 20 do
  begin
    SetWindowPos(Window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE or SWP_NOMOVE or SWP_NOSIZE);
    SetWindowPos(Window, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOACTIVATE or SWP_NOMOVE or SWP_NOSIZE);
    SetForegroundWindow(Window);
    if (GetForegroundWindow = Window) or not WizardForm.Visible then
      Exit;
    Sleep(25);
  end;
end;

procedure WizardShown(Sender: TObject);
begin
  if PreviousWizardOnShow <> nil then
    PreviousWizardOnShow(Sender);
  RaiseWizard;
end;

function HasSwitch(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := True;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
      Exit;
  Result := False;
end;

function IsManagedInstall: Boolean;
begin
  Result := True;
  if PortableBox <> nil then
    Result := not PortableBox.Checked;
end;

function TryPackVersion(Version: String; var Packed: Int64): Boolean;
var
  Parts: array[0..3] of Word;
  Part: String;
  I, Dot, Number: Integer;
begin
  Result := False;
  for I := 0 to 3 do
  begin
    Parts[I] := 0;
    if Version = '' then
      Continue;
    Dot := Pos('.', Version);
    if Dot = 0 then
      Dot := Length(Version) + 1
    else if Dot = Length(Version) then
      Exit;
    Part := Copy(Version, 1, Dot - 1);
    Number := StrToIntDef(Part, -1);
    if (Number < 0) or (Number > 65535) or (IntToStr(Number) <> Part) then
      Exit;
    Parts[I] := Number;
    Delete(Version, 1, Dot);
  end;
  if Version <> '' then
    Exit;
  Packed := PackVersionComponents(Parts[0], Parts[1], Parts[2], Parts[3]);
  Result := True;
end;

function ReadInstalledVersion(Root: Integer; var Installed: String; var Comparison: Integer): Boolean;
var
  InstalledVersion, OfferedVersion: Int64;
begin
  Result := RegQueryStringValue(Root, UninstallKey, 'DisplayVersion', Installed);
  if not Result then
    Exit;
  if (Installed <> '') and TryPackVersion(Installed, InstalledVersion) and
     TryPackVersion('{#AppVersion}', OfferedVersion) then
    Comparison := ComparePackedVersion(InstalledVersion, OfferedVersion)
  else
    // A damaged version entry must not block every install; the files are simply replaced.
    Comparison := -1;
end;

function CheckInstalledVersion(Root: Integer; var Installed: String; var Comparison: Integer;
  var Found: Boolean): Boolean;
begin
  Found := ReadInstalledVersion(Root, Installed, Comparison);
  Result := True;
#ifndef AllowDowngrade
  if Found and (Comparison > 0) then
  begin
    SuppressibleMsgBox(FmtMessage(CustomMessage('InstallerDowngrade'), [Installed, '{#AppVersion}']),
      mbError, MB_OK, IDOK);
    Result := False;
  end;
#endif
end;

// A running exe cannot be opened for writing, so this tells when its process has really exited.
function FileUnlocked(const Path: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := True;
  if not FileExists(Path) then
    Exit;
  try
    Stream := TFileStream.Create(Path, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := False;
  end;
end;

// The window and the background process that waits for a hibernate or sleep schedule are both Shutdown.exe.
function AppRunning: Boolean;
begin
  Result := CheckForMutexes(InstanceMutex + ',' + RunnerMutex);
end;

function WaitUntilClosed(const Exe: String; Milliseconds: Integer): Boolean;
var
  Waited: Integer;
begin
  Waited := 0;
  while (AppRunning or not FileUnlocked(Exe)) and (Waited < Milliseconds) do
  begin
    Sleep(100);
    Waited := Waited + 100;
  end;
  Result := not AppRunning and FileUnlocked(Exe);
end;

procedure SignalEvent(const Name: String);
var
  Handle: THandle;
begin
  Handle := OpenEvent(EVENT_MODIFY_STATE, False, Name);
  if Handle <> 0 then
  begin
    SetEvent(Handle);
    CloseHandle(Handle);
  end;
end;

procedure EndProcess(ProcessId: Integer);
var
  ResultCode: Integer;
begin
  if not Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /PID ' + IntToStr(ProcessId), '', SW_HIDE,
    ewWaitUntilTerminated, ResultCode) then
    ResultCode := -1;
  Log('taskkill ' + IntToStr(ProcessId) + ' exit code ' + IntToStr(ResultCode));
end;

function VariantText(const Value: Variant): String;
begin
  if VarIsNull(Value) or VarIsEmpty(Value) then
    Result := ''
  else
    Result := Value;
end;

// The app starts its background process as "<exe>" --runner; nothing but spaces may follow the switch.
function IsRunnerCommand(const CommandLine: String): Boolean;
var
  Tail: String;
begin
  Tail := '" --runner';
  Result := (Length(CommandLine) > Length(Tail)) and
    (Copy(CommandLine, Length(CommandLine) - Length(Tail) + 1, Length(Tail)) = Tail);
end;

// Other programs know a --runner switch too, so the file has to name this publisher. The shell reads it: WMI's
// CIM_DataFile leaves the manufacturer of a .NET program empty.
function IsOwnFile(const Path: String): Boolean;
var
  Shell, Folder, Item: Variant;
begin
  Result := False;
  if Path = '' then
    Exit;
  try
    Shell := CreateOleObject('Shell.Application');
    Folder := Shell.NameSpace(ExtractFileDir(Path));
    Item := Folder.ParseName(ExtractFileName(Path));
    Result := CompareText(Trim(VariantText(Item.ExtendedProperty('System.Company'))), '{#AppPublisher}') = 0;
  except
    Log('Publisher not read: ' + Path + ': ' + GetExceptionMessage);
  end;
end;

// Ends this app's processes in setup's own session (an elevated setup still runs on the user's desktop): its
// background process, found by the --runner switch the app starts it with wherever that copy lives and whatever the
// file is called, and anything started from Exe. Another program that happens to be called Shutdown.exe, and
// Shutdown in another user's session, are left alone.
procedure EndAppProcesses(const Exe: String);
var
  Session: Cardinal;
  Locator, Service, Found, Item: Variant;
  I: Integer;
  CommandLine, Path: String;
  Runner: Boolean;
begin
  if not ProcessIdToSessionId(GetCurrentProcessId, Session) then
  begin
    Log('Own session unknown, nothing ended');
    Exit;
  end;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Found := Service.ExecQuery('SELECT ProcessId, CommandLine, ExecutablePath FROM Win32_Process ' +
      'WHERE (Name = ''Shutdown.exe'' OR CommandLine LIKE ''%--runner%'') AND SessionId = ' + IntToStr(Session));
    for I := 0 to Found.Count - 1 do
    begin
      Item := Found.ItemIndex(I);
      CommandLine := Trim(Lowercase(VariantText(Item.CommandLine)));
      Path := VariantText(Item.ExecutablePath);
      Runner := IsRunnerCommand(CommandLine) and IsOwnFile(Path);
      if Runner or (CompareText(Path, Exe) = 0) then
      begin
        if Runner then
          EndedRunnerExe := Path;
        EndProcess(Item.ProcessId);
      end;
    end;
  except
    Log('Processes not listed: ' + GetExceptionMessage);
  end;
end;

// The schedule saved in the settings file goes with the app: the background process that carried out a hibernate or
// sleep is gone, and a shutdown or restart timer is cancelled with it. Otherwise a reinstall before the next restart
// would show or pick it up again.
procedure ClearSavedSchedule(const DataDir: String);
var
  Path: String;
  Json: AnsiString;
  Text: String;
begin
  Path := DataDir + '\Shutdown.settings.json';
  if not LoadStringFromFile(Path, Json) then
    Exit;
  Text := String(Json);
  if (StringChangeEx(Text, '"PendingAction": "Hibernate"', '"PendingAction": null', True) +
    StringChangeEx(Text, '"PendingAction": "Sleep"', '"PendingAction": null', True) +
    StringChangeEx(Text, '"PendingAction": "Shutdown"', '"PendingAction": null', True) +
    StringChangeEx(Text, '"PendingAction": "Restart"', '"PendingAction": null', True)) = 0 then
    Exit;
  if not SaveStringToFile(Path, AnsiString(Text), False) then
    Log('Saved schedule not cleared: ' + Path);
end;

// Asks a running Shutdown to close, the same way a newer version takes over. The window closes by itself. What
// can stay is the background process that waits for a hibernate or sleep schedule, or a window that holds a
// schedule it could not save.
// Update (Resume): the background process carries out the schedule saved in the settings file, so it is ended
// without asking and started again from the new files once they are in place (ResumeRunner).
// Uninstall, or a window with an unsaved schedule: ending it cancels the schedule, so the user decides.
function CloseRunningApp(const Exe: String; Resume: Boolean; SilentAnswer: Integer): Boolean;
var
  ResultCode, Waited: Integer;
  WindowStayed, HadRunner, HadSettings: Boolean;
  SettingsPath: String;
  Settings: AnsiString;
begin
  Result := True;
  if not AppRunning and FileUnlocked(Exe) then
    Exit;
  SignalEvent(QuitEvent);
  Waited := 0;
  while CheckForMutexes(InstanceMutex) and (Waited < 5000) do
  begin
    Sleep(100);
    Waited := Waited + 100;
  end;
  WindowStayed := CheckForMutexes(InstanceMutex);
  if not CheckForMutexes(RunnerMutex) and WaitUntilClosed(Exe, 5000) then
    Exit;
  if Resume and not CheckForMutexes(InstanceMutex) then
  begin
    Log('Background process waits for a schedule: ending it, it is started again after the update');
    RunnerStopped := True;
    EndAppProcesses(Exe);
    Result := WaitUntilClosed(Exe, 5000);
    Exit;
  end;
  Result := SuppressibleMsgBox(CustomMessage('InstallerCloseAnyway'), mbConfirmation, MB_YESNO, SilentAnswer) = IDYES;
  if not Result then
    Exit;
  // The background process follows the settings file, not the signal: the message said the schedule is cancelled,
  // so it goes from the settings too, or the next window would start it again.
  SettingsPath := ExpandConstant('{userappdata}\Shutdown\Shutdown.settings.json');
  HadSettings := LoadStringFromFile(SettingsPath, Settings);
  ClearSavedSchedule(ExpandConstant('{userappdata}\Shutdown'));
  HadRunner := CheckForMutexes(RunnerMutex);
  SignalEvent(RunnerCancelEvent);
  if not WaitUntilClosed(Exe, 1000) then
  begin
    EndAppProcesses(Exe);
    // An update into another folder: the window that stayed runs from the old one.
    if InstalledExe <> '' then
      EndAppProcesses(InstalledExe);
  end;
  Result := WaitUntilClosed(Exe, 5000);
  if not Result then
  begin
    // Nothing is installed or removed then, so the schedule stays as it was. Only an uninstall that already ended
    // the background process leaves it cancelled, as the message box said: nothing would carry it out.
    if HadSettings and (Resume or not HadRunner or CheckForMutexes(RunnerMutex)) and
      SaveStringToFile(SettingsPath, Settings, False) then
      RunnerStopped := Resume;
    Exit;
  end;
  // A schedule the app could not save would otherwise keep its Windows timer with nothing left to show or cancel it,
  // so it is cancelled as the message box said. Only a window holds such a schedule: with just the background
  // process left, a pending timer belongs to another program.
  if WindowStayed then
    Exec(ExpandConstant('{sys}\shutdown.exe'), '/a', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

// The background process that setup ended picks the saved schedule up again; with none saved it exits at once.
// Installed: from the new files. Setup stopped early: from the copy it was ended in, as the new files may not exist.
procedure ResumeRunner(Installed: Boolean);
var
  Exe: String;
  ResultCode: Integer;
begin
  if not RunnerStopped then
    Exit;
  RunnerStopped := False;
  Exe := ExpandConstant('{app}\Shutdown.exe');
  if not Installed and (EndedRunnerExe <> '') and FileExists(EndedRunnerExe) then
    Exe := EndedRunnerExe;
  if not ExecAsOriginalUser(Exe, '--runner', ExtractFileDir(Exe), SW_HIDE, ewNoWait, ResultCode) then
    Log('Background process not started again: ' + SysErrorMessage(ResultCode));
end;

function InitializeSetup: Boolean;
var
  UserVersion, MachineVersion: String;
  UserComparison, MachineComparison: Integer;
  UserFound, MachineFound: Boolean;
begin
  AllowSetForegroundWindow(ASFW_ANY);
  Result := CheckInstalledVersion(HKCU, UserVersion, UserComparison, UserFound) and
    CheckInstalledVersion(HKLM, MachineVersion, MachineComparison, MachineFound);
  if not Result then
    Exit;
  if UserFound and (not MachineFound or not IsAdminInstallMode) then
    ExistingRoot := HKCU
  else if MachineFound then
    ExistingRoot := HKLM;
end;

function DesktopShortcut: String;
begin
  Result := ExpandConstant('{autodesktop}\Shutdown.lnk');
end;

function StartShortcut: String;
begin
  Result := ExpandConstant('{autoprograms}\Shutdown.lnk');
end;

// "Shutdown" is also a common name for a shortcut the user made to switch the PC off, so only one that starts the
// app counts as ours. Read through IShellLinkW: WScript.Shell loses characters outside the system code page.
function IsShortcutTo(const Link, Exe: String): Boolean;
var
  Shortcut: IUnknown;
  Target: String;
begin
  Result := False;
  if (Exe = '') or not FileExists(Link) then
    Exit;
  try
    Shortcut := CreateComObject(StringToGuid(ShellLinkClass));
    OleCheck(IPersistFile(Shortcut).Load(Link, 0));
    Target := StringOfChar(#0, 1024);
    OleCheck(IShellLinkW(Shortcut).GetPath(Target, Length(Target), 0, 0));
    if Pos(#0, Target) > 0 then
      SetLength(Target, Pos(#0, Target) - 1);
    Result := CompareText(Target, Exe) = 0;
  except
    Log('Shortcut not readable: ' + GetExceptionMessage);
  end;
end;

function IsOwnShortcut(const Link: String): Boolean;
begin
  Result := IsShortcutTo(Link, ExpandConstant('{app}\Shutdown.exe')) or IsShortcutTo(Link, InstalledExe);
end;

function WantsStartShortcut: Boolean;
begin
  Result := IsManagedInstall;
  if Result and FileExists(StartShortcut) and not IsOwnShortcut(StartShortcut) then
  begin
    Log('Start menu shortcut belongs to something else, left alone');
    Result := False;
  end;
end;

function OwnsOldStartShortcut: Boolean;
begin
  Result := IsManagedInstall and IsOwnShortcut(ExpandConstant('{autoprograms}\Shutdown\Shutdown.lnk'));
end;

function SaveForeignShortcut(const Link, Copy: String): Boolean;
begin
  Result := FileExists(Link) and not IsOwnShortcut(Link) and
    CopyFile(Link, ExpandConstant('{tmp}\') + Copy, False);
end;

procedure PutBackShortcut(var Saved: Boolean; const Link, Copy: String);
begin
  if Saved and not FileExists(Link) and not CopyFile(ExpandConstant('{tmp}\') + Copy, Link, True) then
    Log('Shortcut not put back: ' + Link);
  Saved := False;
end;

// The uninstall log can list a shortcut an earlier version made (up to 1.4.0 the desktop one too), and an update
// carries that log on: a shortcut of the user's own by that name would go with it, so it is put back afterwards.
procedure SaveForeignShortcuts;
begin
  DesktopSaved := SaveForeignShortcut(DesktopShortcut, 'Desktop.lnk');
  StartSaved := SaveForeignShortcut(StartShortcut, 'Start.lnk');
end;

procedure PutBackShortcuts;
begin
  PutBackShortcut(DesktopSaved, DesktopShortcut, 'Desktop.lnk');
  PutBackShortcut(StartSaved, StartShortcut, 'Start.lnk');
end;

// Removes the installed copy, one of the other scope (all users or only me) or in another folder, so two never sit
// side by side.
// The uninstaller of the installed copy, '' without one. Its Windows entry holds the quoted path and a /LOG behind it.
function ExistingUninstaller: String;
var
  Command: String;
begin
  Result := '';
  if not RegQueryStringValue(ExistingRoot, UninstallKey, 'UninstallString', Command) then
    Exit;
  if Copy(Command, 1, 1) = '"' then
  begin
    Delete(Command, 1, 1);
    if Pos('"', Command) > 0 then
      Command := Copy(Command, 1, Pos('"', Command) - 1);
  end;
  if FileExists(Command) then
    Result := Command;
end;

function RemoveExisting: Boolean;
var
  Executable, Args: String;
  ExitCode: Integer;
begin
  Result := False;
  Executable := ExistingUninstaller;
  if Executable = '' then
    Exit;

  // FromSetup: the new version keeps the saved schedule, so the uninstaller leaves it alone.
  Args := '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /FROMSETUP';

  // The uninstaller of an older version does not look whose shortcuts it deletes.
  SaveForeignShortcuts;
  if (ExistingRoot = HKLM) and not IsAdmin then
    Result := ShellExec('runas', Executable, Args, '', SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode)
  else
    Result := Exec(Executable, Args, '', SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode);
  PutBackShortcuts;
  if Result then
    Result := (ExitCode = 0) and not RegKeyExists(ExistingRoot, UninstallKey);
  OldCopyRemoved := Result;
end;

procedure PortableChanged(Sender: TObject);
begin
  if PortableBox.Checked then
  begin
    ManagedDir := WizardForm.DirEdit.Text;
    WizardForm.DirEdit.Text := PortableDir;
  end
  else
  begin
    PortableDir := WizardForm.DirEdit.Text;
    WizardForm.DirEdit.Text := ManagedDir;
  end;
end;

function CreateFinishBox(const Caption: String; Checked: Boolean): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(WizardForm);
  Result.Parent := WizardForm.FinishedPage;
  Result.Caption := Caption;
  Result.Checked := Checked;
end;

procedure InitializeWizard;
var
  Description: TNewStaticText;
begin
  PreviousWizardOnShow := WizardForm.OnShow;
  WizardForm.OnShow := @WizardShown;
  WizardForm.BeveledLabel.Caption := '{#AppCopyright}';
  WizardForm.BeveledLabel.Visible := True;
  // By default the label sits on the footer line, which then runs through the text, and touches the left window edge:
  // center it in the button row and line it up with the page content, at every display scale.
  WizardForm.BeveledLabel.Top := WizardForm.NextButton.Top +
    (WizardForm.NextButton.Height - WizardForm.BeveledLabel.Height) div 2;
  WizardForm.BeveledLabel.Left := WizardForm.InnerNotebook.Left;
  WizardForm.WelcomeLabel1.Caption := CustomMessage('InstallerWelcome');
  WizardForm.WelcomeLabel2.Caption := FmtMessage(CustomMessage('InstallerWelcomeDescription'), ['{#AppVersion}']);

  PortableDir := ExpandConstant('{src}');
  PortableBox := TNewCheckBox.Create(WizardForm);
  PortableBox.Parent := WizardForm.DirEdit.Parent;
  PortableBox.SetBounds(WizardForm.DirEdit.Left, WizardForm.DirEdit.Top + ScaleY(40),
    WizardForm.DirEdit.Width, ScaleY(20));
  PortableBox.Caption := CustomMessage('InstallerPortable');
  PortableBox.OnClick := @PortableChanged;
  SetWindowLong(PortableBox.Handle, GWL_ID, 1002);

  Description := TNewStaticText.Create(WizardForm);
  Description.Parent := PortableBox.Parent;
  Description.AutoSize := False;
  Description.WordWrap := True;
  Description.SetBounds(PortableBox.Left + ScaleX(18), PortableBox.Top + PortableBox.Height,
    PortableBox.Width - ScaleX(18), ScaleY(38));
  Description.Caption := CustomMessage('InstallerPortableDescription');
  if WizardSilent or HasSwitch('/UPDATE') then
  begin
    PortableBox.Visible := False;
    Description.Visible := False;
  end;

  LaunchBox := CreateFinishBox(CustomMessage('InstallerRun'), True);
  // An update keeps the earlier choice, also when it moves between all users and only me; a first install offers it.
  if (ExistingRoot <> 0) and RegQueryStringValue(ExistingRoot, UninstallKey, 'InstallLocation', InstalledExe) then
    InstalledExe := AddBackslash(InstalledExe) + 'Shutdown.exe';
  DesktopBox := CreateFinishBox(CustomMessage('CreateDesktopIcon'), (ExistingRoot = 0) or
    IsShortcutTo(ExpandConstant('{userdesktop}\Shutdown.lnk'), InstalledExe) or
    IsShortcutTo(ExpandConstant('{commondesktop}\Shutdown.lnk'), InstalledExe));
  SetWindowLong(LaunchBox.Handle, GWL_ID, 1003);
  SetWindowLong(DesktopBox.Handle, GWL_ID, 1004);
  RaiseWizard;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Top: Integer;
begin
  // Without a ready page the folder page starts the install, so its button says so.
  if CurPageID = wpSelectDir then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  if CurPageID = wpFinished then
  begin
    Top := WizardForm.FinishedLabel.Top + WizardForm.FinishedLabel.Height + ScaleY(16);
    LaunchBox.SetBounds(WizardForm.FinishedLabel.Left, Top, WizardForm.FinishedLabel.Width, ScaleY(20));
    DesktopBox.SetBounds(LaunchBox.Left, Top + ScaleY(28), LaunchBox.Width, ScaleY(20));
    LaunchBox.Visible := IsManagedInstall;
    DesktopBox.Visible := IsManagedInstall;
    // Not only when the page is closed: left open past the target time, it would cost the user the hibernate or sleep.
    ResumeRunner(True);
  end;
  RaiseWizard;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  App: String;
  ResultCode: Integer;
begin
  // With the old copy gone, a cancel would leave no app at all: a timer would run with nothing to show or stop it.
  if (CurStep = ssInstall) and OldCopyRemoved then
  begin
    WizardForm.CancelButton.Enabled := False;
    Log('Old copy removed, no cancel from here on');
  end;
  if CurStep <> ssDone then
    Exit;
  // A silent setup has no finish page. Never as early as ssPostInstall: the runner could keep a handle on the
  // uninstall data open, and the next update would then write a second uninstaller beside it.
  ResumeRunner(True);
  if not IsManagedInstall then
    Exit;
  App := ExpandConstant('{app}\Shutdown.exe');
  // A shortcut that cannot be written must not keep the app from starting.
  try
    if FileExists(DesktopShortcut) and not IsOwnShortcut(DesktopShortcut) then
      Log('Desktop shortcut belongs to something else, left alone')
    else if DesktopBox.Checked then
      CreateShellLink(DesktopShortcut, '', App, '', ExpandConstant('{app}'), '', 0, SW_SHOWNORMAL)
    else
      DeleteFile(DesktopShortcut);
  except
    Log('Desktop shortcut: ' + GetExceptionMessage);
  end;
  if LaunchBox.Checked and not WizardSilent then
    ExecAsOriginalUser(App, '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, ResultCode);
end;

function InstallRoot: Integer;
begin
  if IsAdminInstallMode then
    Result := HKLM
  else
    Result := HKCU;
end;

// The installed copy sits in another folder than the one chosen now. Left there, its uninstaller would later take the
// Start menu entry and the Windows entry of the new copy with it.
function FolderChanged: Boolean;
begin
  Result := (InstalledExe <> '') and
    (CompareText(ExpandFileName(InstalledExe), ExpandFileName(ExpandConstant('{app}\Shutdown.exe'))) <> 0);
end;

// Runs once the user clicks Install: an update in the same scope and folder simply replaces the files and keeps the
// settings.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CloseRunningApp(ExpandConstant('{app}\Shutdown.exe'), True, IDNO) then
  begin
    ResumeRunner(False);
    Result := CustomMessage('InstallerCloseFailed');
    Exit;
  end;
  if not IsManagedInstall or (ExistingRoot = 0) then
    Exit;
  if ExistingRoot = InstallRoot then
  begin
    if not FolderChanged then
      Exit;
    // Its folder was deleted by hand: nothing left to remove, and the new copy takes over its Windows entry.
    if ExistingUninstaller = '' then
    begin
      Log('Previous copy has no uninstaller any more, nothing to remove');
      Exit;
    end;
  end;
  // A per-user copy has a user-writable uninstaller; it never runs with admin rights, so say what to do instead.
  if (ExistingRoot = HKCU) and (IsAdmin or (InstallRoot <> HKCU)) then
  begin
    ResumeRunner(False);
    Result := CustomMessage('InstallerPerUserFirst');
    Exit;
  end;
  if not RemoveExisting then
  begin
    ResumeRunner(False);
    Result := CustomMessage('InstallerPreviousUninstallFailed');
  end;
end;

// A setup that fails or is cancelled after it ended the background process starts it again from the files in place.
procedure DeinitializeSetup;
begin
  ResumeRunner(False);
end;

procedure DeleteDataFile(const Path: String; var Failed: Boolean);
begin
  if FileExists(Path) and not DeleteFile(Path) then
    Failed := True;
end;

function GetTickCount64: Int64;
  external 'GetTickCount64@kernel32.dll stdcall';
procedure GetSystemTimeAsFileTime(var Time: Int64);
  external 'GetSystemTimeAsFileTime@kernel32.dll stdcall';

// The number after "Key": in compact JSON text, -1 when it is missing.
function JsonNumber(const Text, Key: String): Int64;
var
  P: Integer;
  Digits: String;
begin
  Result := -1;
  P := Pos('"' + Key + '":', Text);
  if P = 0 then
    Exit;
  P := P + Length(Key) + 3;
  Digits := '';
  while (P <= Length(Text)) and (Text[P] >= '0') and (Text[P] <= '9') do
  begin
    Digits := Digits + Text[P];
    P := P + 1;
  end;
  if Digits <> '' then
    Result := StrToInt64Def(Digits, -1);
end;

// The marker the app saves with a schedule (BootInfo.ReadMarker): the record number of the newest Kernel-Boot 27
// event that is not a resume from hibernate. Unlike the uptime it changes on a Fast Startup boot. Empty when unknown.
function CurrentBootMarker: String;
var
  Output: TExecOutput;
  ResultCode, I, P: Integer;
  Line, Digits: String;
begin
  Result := '';
  try
    if not ExecAndCaptureOutput(ExpandConstant('{sys}\wevtutil.exe'),
      'qe System "/q:*[System[Provider[@Name=''Microsoft-Windows-Kernel-Boot''] and EventID=27] and ' +
      'EventData[Data[@Name=''BootType'']!=2]]" /c:1 /rd:true /f:xml', '', SW_HIDE, ewWaitUntilTerminated,
      ResultCode, Output) or (ResultCode <> 0) then
      Exit;
  except
    Log('Boot marker not readable: ' + GetExceptionMessage);
    Exit;
  end;
  for I := 0 to GetArrayLength(Output.StdOut) - 1 do
  begin
    Line := Output.StdOut[I];
    P := Pos('<EventRecordID>', Line);
    if P > 0 then
    begin
      P := P + Length('<EventRecordID>');
      Digits := '';
      while (P <= Length(Line)) and (Line[P] >= '0') and (Line[P] <= '9') do
      begin
        Digits := Digits + Line[P];
        P := P + 1;
      end;
      if Digits <> '' then
        Result := 'boot:' + Digits;
      Exit;
    end;
  end;
end;

// The text value of a key in the settings file with its spaces removed, or empty.
function JsonText(const Text, Key: String): String;
var
  P: Integer;
begin
  Result := '';
  P := Pos('"' + Key + '":"', Text);
  if P = 0 then
    Exit;
  Result := Copy(Text, P + Length(Key) + 4, Length(Text));
  P := Pos('"', Result);
  if P = 0 then
    Result := ''
  else
    Result := Copy(Result, 1, P - 1);
end;

// True when the settings file was last written before Windows started, so its schedule belongs to an earlier
// session whose Windows timer is gone. Any save in this session drops such a schedule, so a newer file is current.
// Only a guess after a Fast Startup boot, where the uptime runs on; the boot marker decides when it can be read.
function WrittenBeforeBoot(const Path: String): Boolean;
var
  Rec: TFindRec;
  Written, NowTime, Boot: Int64;
begin
  Result := False;
  if not FindFirst(Path, Rec) then
    Exit;
  try
    Written := Int64(Rec.LastWriteTime.dwHighDateTime) * 4294967296 + Int64(Rec.LastWriteTime.dwLowDateTime);
  finally
    FindClose(Rec);
  end;
  GetSystemTimeAsFileTime(NowTime);
  // File times count 100 ns steps, the uptime counts milliseconds.
  Boot := NowTime - GetTickCount64 * 10000;
  Result := Written < Boot;
end;

// Shutdown and restart run on the Windows timer. After an interactive uninstall nothing could cancel a pending one,
// so it is cancelled here. Not when setup removes the copy of the other scope: the new version keeps the schedule.
// A schedule from before a restart, or one whose time has passed, is not ours any more: cancelling then could stop
// a shutdown or restart that another program (Windows Update, for example) has started since.
procedure CancelPendingTimer(const DataDir: String);
var
  Path: String;
  Json: AnsiString;
  Text: String;
  Due: Int64;
  ResultCode: Integer;
  Marker, Saved: String;
begin
  Path := DataDir + '\Shutdown.settings.json';
  if not LoadStringFromFile(Path, Json) then
    Exit;
  Text := String(Json);
  StringChangeEx(Text, ' ', '', True);
  if (Pos('"PendingAction":"Shutdown"', Text) = 0) and (Pos('"PendingAction":"Restart"', Text) = 0) then
    Exit;
  Due := JsonNumber(Text, 'PendingDue');
  if (Due >= 0) and (GetTickCount64 >= Due) then
  begin
    Log('Saved schedule is past its time, not cancelling');
    Exit;
  end;
  Marker := CurrentBootMarker;
  Saved := JsonText(Text, 'PendingBoot');
  if (Marker <> '') and (Pos('boot:', Saved) = 1) then
  begin
    if Saved <> Marker then
    begin
      Log('Saved schedule is from before the last restart, not cancelling');
      Exit;
    end;
  end
  else if WrittenBeforeBoot(Path) then
  begin
    Log('Saved schedule is from before the last restart, not cancelling');
    Exit;
  end;
  Exec(ExpandConstant('{sys}\shutdown.exe'), '/a', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

// Run by setup to remove the copy of the other scope or folder (RemoveExisting); any other uninstall, silent or not, is the
// user's own and cancels what Shutdown has scheduled.
function UninstallFromSetup: Boolean;
begin
  Result := HasSwitch('/FROMSETUP');
end;

function SessionText(InfoClass: Integer): String;
var
  Buffer: THandle;
  Bytes: Cardinal;
begin
  Result := '';
  if not WTSQuerySessionInformation(0, WTS_CURRENT_SESSION, InfoClass, Buffer, Bytes) then
    Exit;
  Result := StringOfChar(#0, 512);
  CopyText(Result, Buffer, Length(Result));
  WTSFreeMemory(Buffer);
  Result := Copy(Result, 1, Pos(#0, Result) - 1);
end;

// A standard user confirms the uninstall with the password of an administrator: it then runs in that account and
// reaches neither the settings nor the timer of the signed-in user. An account that cannot be read counts as the same.
function RunsInOtherAccount: Boolean;
var
  Own, User: String;
  Size: Cardinal;
begin
  Result := False;
  User := SessionText(WTSUserName);
  Size := 512;
  Own := StringOfChar(#0, Size);
  if (User <> '') and GetUserNameEx(NameSamCompatible, Own, Size) then
  begin
    Result := CompareText(Copy(Own, 1, Pos(#0, Own) - 1), SessionText(WTSDomainName) + '\' + User) <> 0;
    if not Result then
      Log('Uninstalling with the account of the signed-in user');
  end;
#ifdef TestOtherAccount
  Result := True;
#endif
end;

procedure WarnOtherAccount;
begin
  if UninstallFromSetup or not RunsInOtherAccount then
    Exit;
  Log('Uninstalling with another account than the signed-in one');
  if UninstallSilent then
    Exit;
  if SuppressibleMsgBox(CustomMessage('InstallerOtherAccount'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2,
    IDYES) <> IDYES then
    Abort;
end;

// The files cannot be removed while the app runs, so close it before anything is removed or stop here. With message
// boxes suppressed, an uninstall by the user answers yes: it was asked to remove the app.
procedure CloseBeforeUninstall;
var
  SilentAnswer: Integer;
begin
  if UninstallFromSetup then
    SilentAnswer := IDNO
  else
    SilentAnswer := IDYES;
  if CloseRunningApp(ExpandConstant('{app}\Shutdown.exe'), False, SilentAnswer) then
    Exit;
  SuppressibleMsgBox(CustomMessage('InstallerCloseFailed'), mbError, MB_OK, IDOK);
  Abort;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  Failed: Boolean;
begin
  // The first step after the user has confirmed the uninstall: a No there leaves the app and its timer alone.
  if CurUninstallStep = usAppMutexCheck then
  begin
    WarnOtherAccount;
    CloseBeforeUninstall;
  end;
  DataDir := ExpandConstant('{userappdata}\Shutdown');
  if (CurUninstallStep = usUninstall) and not UninstallFromSetup then
  begin
    CancelPendingTimer(DataDir);
    ClearSavedSchedule(DataDir);
  end;
  if CurUninstallStep = usUninstall then
    SaveForeignShortcuts;
  if (CurUninstallStep = usUninstall) and not UninstallSilent then
  begin
    // Asked after the standard confirmation, which Inno Setup always shows; data stays unless the user opts in.
    DeleteAppData := MsgBox(CustomMessage('InstallerDeleteAppData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    // Created from the finish page, so the uninstall log does not list it.
    if IsShortcutTo(DesktopShortcut, ExpandConstant('{app}\Shutdown.exe')) then
      DeleteFile(DesktopShortcut);
    PutBackShortcuts;
    // The app writes these itself when it first shows a notification, so the uninstall log does not list them.
    RegDeleteKeyIncludingSubkeys(HKCU, NotificationKey);
    DeleteFile(DataDir + '\notify.png');
  end;
  if (CurUninstallStep <> usPostUninstall) or not DeleteAppData then
    Exit;
  // Only the app's own files: the folder name is generic, so anything else in it stays.
  Failed := False;
  DeleteDataFile(DataDir + '\Shutdown.settings.json', Failed);
  DeleteDataFile(DataDir + '\Shutdown.settings.json.new', Failed);
  DeleteDataFile(DataDir + '\Shutdown.settings.json.bad', Failed);
  DeleteDataFile(DataDir + '\logs\shutdown.log', Failed);
  DeleteDataFile(DataDir + '\logs\shutdown.log.1', Failed);
  RemoveDir(DataDir + '\logs');
  RemoveDir(DataDir);
  if Failed then
    MsgBox(CustomMessage('InstallerDeleteAppDataFailed'), mbError, MB_OK);
end;
