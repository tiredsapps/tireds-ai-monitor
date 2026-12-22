; Tired's AI Monitor installer (Inno Setup 6, https://jrsoftware.org/isinfo.php)
; Built by tools\build-release.ps1, which passes:
;   /DAppVersion=<version>  /DSourceDir=<the published folder>  /DOutDir=<dist\version>  /DIconFile=<src\AIMonitor\app.ico>
; A normal folder of files: no single-file bundle, no packer.
;
; Install for all users  -> C:\Program Files\Tired's AI Monitor (asks for admin)
; Install for me only    -> %LOCALAPPDATA%\Programs\Tired's AI Monitor (no admin)
; The folder can be changed on the "Select Destination Location" page.
; Uninstall asks whether to delete the user's data in %LOCALAPPDATA%\TiredsAIMonitor (default: keep).
; Silent uninstall keeps the data unless /REMOVEUSERDATA is given.

#ifndef AppLabel
  #define AppLabel ""
#endif
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir is not set (run tools\build-release.ps1)
#endif
#ifndef OutDir
  #define OutDir "."
#endif
#ifndef IconFile
  #error IconFile is not set (run tools\build-release.ps1)
#endif

#define AppName "Tired's AI Monitor"
#define AppExe "TiredsAIMonitor.exe"
#define RepoUrl "https://github.com/tiredsapps/tireds-ai-monitor"

[Setup]
AppId={{D3605575-1A34-4EB7-9221-6BA2AE1F4FF1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}{#AppLabel}
AppPublisher=Tired's
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
AppCopyright=Copyright (C) 2026 Tired's AI Monitor contributors. GPLv3.
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany=Tired's
VersionInfoDescription={#AppName} setup
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
; "for all users" (admin) is the default; "for me only" needs no admin rights
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
LicenseFile={#SourceDir}\LICENSE
SetupIconFile={#IconFile}
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir={#OutDir}
OutputBaseFilename=TiredsAIMonitor-{#AppVersion}-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
; the app holds this mutex while it runs (App.xaml.cs): setup and the uninstaller ask to close it first,
; so no files are left behind in use
AppMutex=AIMonitor.SingleInstance

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Comment: "Run, watch, test and chat with your local AI"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
function HasParam(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
    begin
      Result := True;
      Exit;
    end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  Remove: Boolean;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  DataDir := ExpandConstant('{localappdata}\TiredsAIMonitor');
  if not DirExists(DataDir) then Exit;
  Log('User data folder found: ' + DataDir);
  if UninstallSilent then
    Remove := HasParam('/REMOVEUSERDATA')
  else
    Remove := MsgBox('Also delete your chats, settings, benchmark history and personas?' + #13#10#13#10 +
      DataDir + #13#10#13#10 +
      'Choose No to keep them (for example, to reinstall later). No is the default.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  if Remove then
  begin
    Log('User data: removing ' + DataDir);
    DelTree(DataDir, True, True, True);
  end
  else
    Log('User data: kept ' + DataDir);
end;
