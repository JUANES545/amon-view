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
PrivilegesRequired=admin
CloseApplications=no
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
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,settings.json,desktop-labels.sqlite*,*diagnostic*.json"

#ifdef ProtectedInstall
[Icons]
Name: "{commonprograms}\Amon View (Protected)"; Filename: "{app}\MissionView.exe"; Parameters: "--settings"; WorkingDir: "{app}"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Target: String;
begin
  Target := ExpandConstant('{commonpf64}\Amon View Protected');
  Result := '';
  if CompareText(ExpandConstant('{app}'), Target) <> 0 then
    Result := 'Amon View (Protected) requires its fixed Program Files directory.'
  else if DirExists(Target) or FileExists(Target) then
    Result := 'Quit Amon View from the tray. In Windows Settings > Apps > Installed apps, uninstall Amon View (Protected), then run this setup again. Your profile stays in LocalAppData. Setup will not reuse an existing folder.';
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
