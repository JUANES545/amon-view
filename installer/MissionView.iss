#ifndef AppVersion
  #error AppVersion must come from the release plan.
#endif
#ifndef PublishDir
  #error PublishDir must point to a verified self-contained publish.
#endif
#ifndef OutputDir
  #error OutputDir is required.
#endif
#ifndef GuardPath
  #error The machine installation preflight is required.
#endif
#if !FileExists(PublishDir + "\amon_engine.dll") || FileExists(PublishDir + "\amon_navigation.dll")
  #error Only the verified Amon View production engine may be packaged.
#endif

[Setup]
AppId={{EBCE0479-6557-4200-B7A9-896378FE24C5}
AppName=Amon View
DefaultDirName={commonpf64}\Amon View Protected
DefaultGroupName=Amon View
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
UsePreviousGroup=no
PrivilegesRequired=admin
CloseApplications=no
SetupMutex=Global\AmonView.Protected.Setup.EBCE0479-6557-4200-B7A9-896378FE24C5
UninstallLogMode=append
OutputBaseFilename=MissionView-{#AppVersion}-Setup
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=Amon View contributors
AppPublisherURL=https://github.com/JUANES545/amon-view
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
Source: "{#GuardPath}"; Flags: dontcopy noencryption
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,settings.json,desktop-labels.sqlite*,*diagnostic*.json"

[Icons]
Name: "{commonprograms}\Amon View"; Filename: "{app}\MissionView.exe"; Parameters: "--settings"; WorkingDir: "{app}"; Check: NeedsShortcut

[Code]
var
  UpgradeLegacy: Boolean;

function CheckProtectedInstall(Directory: String): Integer;
  external 'CheckProtectedInstall@files:ProtectedUpgrade.dll stdcall setuponly';

function NeedsShortcut: Boolean;
begin
  Result := not FileExists(ExpandConstant('{commonprograms}\Amon View.lnk'));
end;

function CheckDestination: String;
var
  Target, Version, Shortcut: String;
  Status: Integer;
begin
  Target := ExpandConstant('{commonpf64}\Amon View Protected');
  Shortcut := ExpandConstant('{commonprograms}\Amon View.lnk');
  if ExpandConstant('{app}') <> Target then
    Status := 2
  else
    Status := CheckProtectedInstall(Target);
  Log(Format('Amon View installation preflight: %d', [Status]));
  Version := '';
  if Status = 1 then begin
    if not RegQueryStringValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{EBCE0479-6557-4200-B7A9-896378FE24C5}_is1', 'DisplayVersion', Version) then
      Status := 3;
  end;
  UpgradeLegacy := (Status = 1) and (Version <> '1.2.18');
  case Status of
    0, 1: begin
      { The old registration can only block setup. Never read a user path or uninstall command. }
      if RegKeyExists(HKCU64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{E983258E-4F39-4514-96FD-BCC8D270BAAF}_is1') then
        Result := 'An older per-user copy of Amon View is installed. Close Setup. In Windows Settings > Apps > Installed apps, uninstall only the per-user copy. Keep the Program Files installation and run Setup again.'
      else if DirExists(Shortcut) then
        Result := 'The shared Amon View shortcut path is occupied.'
      else if FileExists(Shortcut) then begin
        Result := 'Setup could not verify the shared Amon View shortcut. It will not overwrite it.';
        if (Status = 1) and (Version = '1.2.18') then begin
          if CompareText(GetSHA256OfFile(Shortcut), 'A0FADEB74FF4F82A26070F682D4125F29B6457BBE57C3B3B171DE33A3EEBF7A9') = 0 then
            Result := '';
        end;
      end else
        Result := '';
    end;
    2: Result := 'Amon View requires its fixed local Program Files directory.';
    3: Result := 'Setup requires a clean installation or a verified machine installation of Amon View 1.2.2, 1.2.14, 1.2.17 or 1.2.18. For 1.2.19, uninstall that version in Windows Settings > Apps > Installed apps first. Leave unregistered folders in place.';
    4: Result := 'Setup found an unsafe path, link or permission. Do not change permissions to continue.';
    5: Result := 'The files or uninstall records do not match the registered version. Setup left them in place.';
    6: Result := 'Quit Amon View from the tray in all Windows sessions and close any programs using its files. Then try again.';
  else
    Result := 'Setup could not verify the installation. No files were replaced.';
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := CheckDestination;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Problem, LegacyShortcut: String;
begin
  if CurStep = ssInstall then begin
    Problem := CheckDestination;
    if Problem <> '' then begin
      SuppressibleMsgBox(Problem, mbError, MB_OK, IDOK);
      Abort;
    end;
  end else if (CurStep = ssPostInstall) and UpgradeLegacy then begin
    LegacyShortcut := ExpandConstant('{commonprograms}\Amon View (Protected).lnk');
    if not FileExists(ExpandConstant('{commonprograms}\Amon View.lnk')) then
      RaiseException('Setup could not create the shared Amon View shortcut. The previous shortcut was kept.');
    if FileExists(LegacyShortcut) and not DeleteFile(LegacyShortcut) then
      RaiseException('Setup could not remove the previous shared shortcut. Check the Start menu before opening Amon View.');
  end;
end;
