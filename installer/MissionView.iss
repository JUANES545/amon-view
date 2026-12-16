#ifndef AppVersion
  #error AppVersion must come from the release plan.
#endif
#ifndef PublishDir
  #error PublishDir must point to a verified self-contained publish.
#endif
#ifndef OutputDir
  #error OutputDir is required.
#endif
#if !FileExists(PublishDir + "\amon_engine.dll") || FileExists(PublishDir + "\amon_navigation.dll")
  #error Only the verified Amon View production engine may be packaged.
#endif

[Setup]
#ifdef ProtectedInstall
AppId={{EBCE0479-6557-4200-B7A9-896378FE24C5}
AppName=Amon View (Protected)
DefaultDirName={commonpf64}\Amon View Protected
DefaultGroupName=Amon View (Protected)
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
UsePreviousGroup=no
PrivilegesRequired=admin
CloseApplications=no
SetupMutex=Global\AmonView.Protected.Setup.EBCE0479-6557-4200-B7A9-896378FE24C5
UninstallLogMode=append
OutputBaseFilename=MissionView-{#AppVersion}-Protected-Setup
#else
AppId={{E983258E-4F39-4514-96FD-BCC8D270BAAF}
AppName=Amon View
DefaultDirName={localappdata}\Programs\MissionView
DefaultGroupName=Amon View
DisableDirPage=no
PrivilegesRequired=lowest
CloseApplications=yes
CloseApplicationsFilter=WindowScatter.exe,MissionView.exe
OutputBaseFilename=MissionView-{#AppVersion}-Setup
#endif
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=Amon View contributors
AppPublisherURL=https://github.com/JUANES545/missionview
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.26100
LicenseFile={#PublishDir}\LICENSE
OutputDir={#OutputDir}
OutputManifestFile=InnoFiles.tsv
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\branding\MissionView.ico
UninstallDisplayIcon={app}\MissionView.exe
RestartApplications=no

[Files]
#ifdef ProtectedInstall
Source: "{#GuardPath}"; Flags: dontcopy noencryption
#endif
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,settings.json,desktop-labels.sqlite*,*diagnostic*.json"

#ifdef ProtectedInstall
[Icons]
Name: "{commonprograms}\Amon View (Protected)"; Filename: "{app}\MissionView.exe"; Parameters: "--settings"; WorkingDir: "{app}"; Check: NeedsProtectedShortcut

[Code]
function CheckProtectedInstall(Directory: String): Integer;
  external 'CheckProtectedInstall@files:ProtectedUpgrade.dll stdcall setuponly';

function NeedsProtectedShortcut: Boolean;
begin
  Result := not FileExists(ExpandConstant('{commonprograms}\Amon View (Protected).lnk'));
end;

function CheckDestination: String;
var
  Target: String;
  Status: Integer;
begin
  Target := ExpandConstant('{commonpf64}\Amon View Protected');
  if ExpandConstant('{app}') <> Target then
    Status := 2
  else
    Status := CheckProtectedInstall(Target);
  Log(Format('Protected installation preflight: %d', [Status]));
  case Status of
    0, 1: Result := '';
    2: Result := 'Amon View (Protected) requires its fixed local Program Files directory.';
    3: Result := 'Setup could not verify the registered protected 1.2.2 installation. Check the installed version. Setup cannot replace other versions or unregistered folders.';
    4: Result := 'Setup found an unsafe path, link or permission. Do not change permissions to continue.';
    5: Result := 'The protected files or uninstall records differ from the verified 1.2.2 package. Setup left them in place.';
    6: Result := 'Quit Amon View from the tray in all Windows sessions and close any programs using its files. Then try again.';
  else
    Result := 'Setup could not verify the protected installation. No files were replaced.';
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := CheckDestination;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Problem: String;
begin
  if CurStep = ssInstall then begin
    Problem := CheckDestination;
    if Problem <> '' then begin
      SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
      Abort;
    end;
  end;
end;
#else
[InstallDelete]
Type: files; Name: "{app}\WindowScatter.exe"
Type: files; Name: "{app}\WindowScatter.dll"
Type: files; Name: "{app}\WindowScatter.deps.json"
Type: files; Name: "{app}\WindowScatter.runtimeconfig.json"
Type: files; Name: "{group}\MissionView.lnk"

[Icons]
Name: "{group}\Amon View"; Filename: "{app}\MissionView.exe"; Parameters: "--settings"; WorkingDir: "{app}"

[Run]
Filename: "{app}\MissionView.exe"; Description: "Reopen Amon View"; Flags: postinstall nowait skipifsilent runasoriginaluser; Check: RestartRequested

[Code]
function RestartRequested: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/RESTARTMISSIONVIEW') = 0 then
    begin
      Result := True;
      Exit;
    end;
end;
#endif
