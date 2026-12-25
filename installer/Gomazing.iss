#define MyAppName "Sergevsk Online"
#define MyAppVersion "0.2.1"
#define MyAppPublisher "Sergevsk Online"
#define MyAppExeName "Sergevsk Online.exe"
#define LegacyExeName "Gomazing 8.0.exe"

[Setup]
AppId={{B7D2C4A1-5F0E-4B2A-9C8D-3E6A1F7B9C20}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion=0.2.1.0
DefaultDirName={localappdata}\Programs\Sergevsk Online
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=Sergevsk-Online-Setup
SetupIconFile=..\Launcher\Assets\logo.ico
UninstallDisplayIcon={app}\{code:InstalledExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"; Flags: unchecked

[Files]
Source: "..\dist\{#MyAppExeName}"; DestDir: "{app}"; DestName: "{code:InstalledExe}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{code:InstalledExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{code:InstalledExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{code:InstalledExe}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
function InstalledExe(Param: String): String;
begin
  if FileExists(ExpandConstant('{app}\{#LegacyExeName}')) then
    Result := '{#LegacyExeName}'
  else
    Result := '{#MyAppExeName}';
end;
