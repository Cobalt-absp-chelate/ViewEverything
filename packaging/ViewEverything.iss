#ifndef PublishDir
  #error PublishDir must point to the published Windows application.
#endif
#ifndef AppVersion
  #define AppVersion "1.2.0"
#endif

#define AppExe "ViewEverything.exe"
#ifdef InstallerSmoke
  #define ProductName "ViewEverything Installer Smoke Test"
  #define ProductId "ViewEverything.InstallerSmoke"
  #define RunValue "ViewEverything.InstallerSmoke"
#else
  #define ProductName "ViewEverything"
  #define ProductId "ViewEverything.Native"
  #define RunValue "ViewEverything"
#endif

[Setup]
AppId={#ProductId}
AppName={#ProductName}
AppVersion={#AppVersion}
AppPublisher=ViewEverything
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#ProductName} Setup
DefaultDirName={localappdata}\Programs\{#ProductName}
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\{#AppExe}
OutputBaseFilename=ViewEverything-Setup-x64
WizardStyle=modern
ChangesAssociations=yes
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
#ifndef InstallerSmoke
AppMutex={code:ViewEverythingMutex}
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
#ifdef ChineseMessages
Name: "simplifiedchinese"; MessagesFile: "{#ChineseMessages}"
#endif

[CustomMessages]
english.StartShortcut=Add a Start menu shortcut
english.DesktopShortcut=Add a desktop shortcut
english.StartAtLogin=Start in the notification area when I sign in
english.LaunchViewEverything=Open ViewEverything
#ifdef ChineseMessages
simplifiedchinese.StartShortcut=创建开始菜单快捷方式
simplifiedchinese.DesktopShortcut=创建桌面快捷方式
simplifiedchinese.StartAtLogin=登录时在通知区域启动
simplifiedchinese.LaunchViewEverything=打开 ViewEverything
#endif

[Tasks]
Name: "startmenu"; Description: "{cm:StartShortcut}"
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; Flags: unchecked
Name: "startup"; Description: "{cm:StartAtLogin}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#ProductName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: startmenu
Name: "{autodesktop}\{#ProductName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#RunValue}"; ValueData: """{app}\{#AppExe}"" --tray"; Tasks: startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#RunValue}"; Flags: deletevalue; Tasks: not startup; Check: UsesInstalledStartup

[InstallDelete]
Type: files; Name: "{autoprograms}\{#ProductName}.lnk"; Tasks: not startmenu; Check: IsExistingInstall
Type: files; Name: "{autodesktop}\{#ProductName}.lnk"; Tasks: not desktopicon; Check: IsExistingInstall

#ifndef InstallerSmoke
[Run]
Filename: "{app}\{#AppExe}"; Parameters: "--register"; WorkingDir: "{app}"; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchViewEverything}"; Flags: postinstall skipifsilent nowait unchecked
#endif

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#ProductId}_is1';
  ClassesKey = 'Software\Classes';
  ProgId = 'ViewEverything.File';
  CapabilitiesKey = 'Software\ViewEverything\Capabilities';

var
  ExistingPath: String;

#ifndef InstallerSmoke
function ProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): Boolean;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';

function ViewEverythingMutex(Param: String): String;
var
  SessionId: Cardinal;
begin
  Result := '';
  if ProcessIdToSessionId(GetCurrentProcessId, SessionId) then
    Result := 'Local\ViewEverything.Native-' + IntToStr(SessionId);
end;
#endif

function IsExistingInstall: Boolean;
begin
  Result := ExistingPath <> '';
end;

function StartupMatches(const Directory: String): Boolean;
var
  Value: String;
begin
  Result := (Directory <> '') and RegQueryStringValue(HKCU, RunKey, '{#RunValue}', Value) and
    (CompareText(Value, '"' + AddBackslash(Directory) + '{#AppExe}" --tray') = 0);
end;

function UsesInstalledStartup: Boolean;
begin
  Result := StartupMatches(ExpandConstant('{app}')) or StartupMatches(ExistingPath);
end;

function ExplicitTaskSelection: Boolean;
var
  I: Integer;
  Arg: String;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    Arg := UpperCase(ParamStr(I));
    if (Pos('/TASKS=', Arg) = 1) or (Pos('/MERGETASKS=', Arg) = 1) or (Pos('/LOADINF=', Arg) = 1) then
    begin
      Result := True;
      exit;
    end;
  end;
end;

procedure InitializeWizard;
begin
  if RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', ExistingPath) then
  begin
    if not ExplicitTaskSelection then
    begin
      if StartupMatches(ExistingPath) then
        WizardSelectTasks('startup')
      else
        WizardSelectTasks('!startup');
    end;
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
#ifndef InstallerSmoke
var
  Command, Registration, Ext, LinkKey: String;
  ExtensionsList: TArrayOfString;
  Sep: Integer;
#endif
begin
  if Step <> usPostUninstall then
    exit;
  if StartupMatches(ExpandConstant('{app}')) then
    RegDeleteValue(HKCU, RunKey, '{#RunValue}');

#ifndef InstallerSmoke
  { The app registers these entries when the user requests it in settings. }
  if not RegQueryStringValue(HKCU, ClassesKey + '\' + ProgId + '\shell\open\command', '', Command) or
    (CompareText(Command, '"' + ExpandConstant('{app}\{#AppExe}') + '" "%1"') <> 0) then
    exit;

  if RegGetValueNames(HKCU, CapabilitiesKey + '\FileAssociations', ExtensionsList) then
  begin
    for Sep := 0 to GetArrayLength(ExtensionsList) - 1 do
    begin
      Ext := ExtensionsList[Sep];
      if (Copy(Ext, 1, 1) = '.') and (Pos('\', Ext) = 0) then
      begin
        LinkKey := ClassesKey + '\' + Ext + '\OpenWithProgids';
        RegDeleteValue(HKCU, LinkKey, ProgId);
        RegDeleteKeyIfEmpty(HKCU, LinkKey);
      end;
    end;
  end;
  if RegQueryStringValue(HKCU, 'Software\RegisteredApplications', 'ViewEverything', Registration) and
    (CompareText(Registration, CapabilitiesKey) = 0) then
    RegDeleteValue(HKCU, 'Software\RegisteredApplications', 'ViewEverything');
  RegDeleteKeyIncludingSubkeys(HKCU, CapabilitiesKey);
  RegDeleteKeyIfEmpty(HKCU, 'Software\ViewEverything');
  RegDeleteKeyIncludingSubkeys(HKCU, ClassesKey + '\' + ProgId);
#endif
end;
