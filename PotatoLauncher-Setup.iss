#define MyAppName "Potato Launcher"
#define MyAppVersion "0.10.1"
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
OutputDir=Installer
OutputBaseFilename=PotatoLauncher-Setup-0.10.1
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupLogging=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"; Flags: unchecked
Name: "portablemode"; Description: "Хранить настройки, Minecraft и Java рядом с EXE (портативный режим)"; GroupDescription: "Режим хранения данных:"; Flags: unchecked

[Files]
Source: "InstallerPayload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить Potato Launcher"; Flags: postinstall nowait skipifsilent

[Code]
function IsNet48OrLater: Boolean;
var
  Release: Cardinal;
begin
  Result := False;
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
    Result := Release >= 528040;
  if not Result then
    if RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) then
      Result := Release >= 528040;
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not IsNet48OrLater then
  begin
    MsgBox('.NET Framework 4.8 не найден. Установи .NET Framework 4.8 и повтори установку Potato Launcher.', mbError, MB_OK);
    Result := False;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  FlagPath: String;
begin
  if CurStep = ssPostInstall then
  begin
    FlagPath := ExpandConstant('{app}\portable.flag');
    if WizardIsTaskSelected('portablemode') then
      SaveStringToFile(FlagPath, 'Portable mode enabled' + #13#10, False)
    else if FileExists(FlagPath) then
      DeleteFile(FlagPath);
  end;
end;
