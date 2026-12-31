; SnapDo installer (Inno Setup 6.3 or later). build/publish.ps1 compiles it for each runtime:
;   ISCC.exe /DAppVersion=0.14.0 /DNumericVersion=0.14.0.0 /DRuntime=win-x64 /DSourceExe=...\SnapDo.exe /DOutputDir=... SnapDo.iss
;
; Installs for the current Windows user only (no admin rights): %LocalAppData%\Programs\SnapDo, a Start menu
; shortcut and an entry in Settings > Apps. SnapDo's built-in updater keeps the installed copy up to date.
; Uninstalling keeps your tasks (%AppData%\SnapDo) unless you choose to delete them.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef NumericVersion
  #define NumericVersion "0.0.0.0"
#endif
#ifndef Runtime
  #define Runtime "win-x64"
#endif
#ifndef SourceExe
  #error Pass /DSourceExe=<path to the published SnapDo.exe>
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#if Runtime == "win-arm64"
  #define Arch "arm64"
#else
  #define Arch "x64compatible"
#endif

[Setup]
; Never change AppId: it is how Windows (and the updater) recognise an installed SnapDo.
AppId={{26FE4A2D-C727-4222-B459-19276361BB7B}
AppName=SnapDo
AppVersion={#AppVersion}
AppVerName=SnapDo {#AppVersion}
AppPublisher=SnapDo
AppPublisherURL=https://github.com/keleshteri/snapdo
AppSupportURL=https://github.com/keleshteri/snapdo/issues
AppUpdatesURL=https://github.com/keleshteri/snapdo/releases
VersionInfoVersion={#NumericVersion}
VersionInfoProductName=SnapDo
VersionInfoDescription=SnapDo setup
PrivilegesRequired=lowest
DefaultDirName={autopf}\SnapDo
DisableProgramGroupPage=yes
DisableDirPage=auto
DisableReadyPage=yes
ArchitecturesAllowed={#Arch}
ArchitecturesInstallIn64BitMode={#Arch}
MinVersion=10.0.17763
; The running SnapDo holds this mutex; Setup and the uninstaller ask you to exit it first.
AppMutex=SnapDo.SingleInstance
CloseApplications=yes
RestartApplications=no
UninstallDisplayName=SnapDo
UninstallDisplayIcon={app}\SnapDo.exe
SetupIconFile=..\apps\desktop\Assets\SnapDo.ico
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=SnapDo-{#AppVersion}-{#Runtime}-setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; Flags: unchecked
Name: "startup"; Description: "&Start SnapDo when I sign in to Windows"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion
#ifdef Notices
Source: "{#Notices}"; DestDir: "{app}"; Flags: ignoreversion
#endif

[Icons]
Name: "{autoprograms}\SnapDo"; Filename: "{app}\SnapDo.exe"
Name: "{autodesktop}\SnapDo"; Filename: "{app}\SnapDo.exe"; Tasks: desktopicon

[Registry]
; The same entry Settings > "Start SnapDo when I sign in to Windows" writes.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SnapDo"; \
  ValueData: """{app}\SnapDo.exe"" --startup"; Tasks: startup

[Run]
Filename: "{app}\SnapDo.exe"; Description: "Start SnapDo now"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Left by the built-in updater until the next start.
Type: files; Name: "{app}\SnapDo.exe.old"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

{ True if Text mentions this install's SnapDo.exe (plain or JSON-escaped path). }
function PointsHere(Text: String): Boolean;
var
  Exe, Escaped: String;
begin
  Exe := Lowercase(ExpandConstant('{app}\SnapDo.exe'));
  Escaped := Exe;
  StringChangeEx(Escaped, '\', '\\', True);
  Text := Lowercase(Text);
  Result := (Pos(Exe, Text) > 0) or (Pos(Escaped, Text) > 0);
end;

{ "Start with Windows", if it starts this copy. }
procedure RemoveStartupEntry;
var
  Value: String;
begin
  if RegQueryStringValue(HKCU, RunKey, 'SnapDo', Value) and PointsHere(Value) then
    RegDeleteValue(HKCU, RunKey, 'SnapDo');
end;

{ The browser extension's connection (Settings > Browser extension), if it goes to this copy. }
procedure RemoveBrowserHost(Key: String);
var
  Manifest: String;
  Content: AnsiString;
begin
  if not RegQueryStringValue(HKCU, Key, '', Manifest) then
    Exit;
  if (not FileExists(Manifest)) or (LoadStringFromFile(Manifest, Content) and PointsHere(String(Content))) then
    RegDeleteKeyIncludingSubkeys(HKCU, Key);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    RemoveStartupEntry;
    RemoveBrowserHost('Software\Google\Chrome\NativeMessagingHosts\com.snapdo.capture');
    RemoveBrowserHost('Software\Microsoft\Edge\NativeMessagingHosts\com.snapdo.capture');
  end;
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
  begin
    DataDir := ExpandConstant('{userappdata}\SnapDo');
    if DirExists(DataDir) then
      if MsgBox('Also delete your SnapDo tasks, settings and backups?' + #13#10#13#10 +
                'They are in ' + DataDir + '. Choose No to keep them, for example to reinstall later.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
