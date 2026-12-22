[Setup]
AppName=GameBoost
AppVersion=2.1
DefaultDirName={autopf}\GameBoost
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
OutputDir=out
OutputBaseFilename=GameBoost-Setup
UninstallDisplayIcon={app}\GameBoost.exe
[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
[Files]
Source: "GameBoost.exe"; DestDir: "{app}"
[Tasks]
Name: "desktop"; Description: "Создать ярлык на рабочем столе"
[Icons]
Name: "{autoprograms}\GameBoost"; Filename: "{app}\GameBoost.exe"
Name: "{autodesktop}\GameBoost"; Filename: "{app}\GameBoost.exe"; Tasks: desktop
[Run]
Filename: "{app}\GameBoost.exe"; Description: "Запустить GameBoost"; Flags: nowait postinstall skipifsilent
