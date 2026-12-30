#ifndef MyAppVersion
  #define MyAppVersion "2.0.0"
#endif

#ifndef SourceRoot
  #define SourceRoot "..\.."
#endif

#define MyAppName "Potato Launcher"
#define MyAppPublisher "Potato Launcher Project"
#define MyAppExeName "PotatoLauncher.exe"

[Setup]
AppId={{B8A4F5A2-2F9E-4E7D-9D25-0A70A1A0C001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\PotatoLauncher
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
OutputDir={#SourceRoot}\artifacts\installer
OutputBaseFilename=PotatoLauncher-{#MyAppVersion}-Setup-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupLogging=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "portablemode"; Description: "Store settings, Minecraft files and Java beside the launcher (portable mode)"; GroupDescription: "Data storage:"; Flags: unchecked

[Files]
Source: "{#SourceRoot}\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch Potato Launcher"; Flags: postinstall nowait skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  FlagPath: String;
begin
  if CurStep = ssPostInstall then
  begin
    FlagPath := ExpandConstant('{app}\portable.flag');
    if WizardIsTaskSelected('portablemode') then
    begin
      ForceDirectories(ExpandConstant('{app}\data'));
      SaveStringToFile(FlagPath, 'Portable mode enabled' + #13#10, False);
    end;
    { Deliberately do not remove an existing portable.flag when the task is unchecked.
      This preserves an existing portable installation and its data during upgrades. }
  end;
end;
