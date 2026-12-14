[Setup]
AppName=ChinphaJournal
AppVersion=1.1.3
AppPublisher=Chinpha
DefaultDirName={autopf}\ChinphaJournal
DefaultGroupName=ChinphaJournal
OutputDir=D:\TroChoi\ChinphaJournal\Installer
OutputBaseFilename=ChinphaJournal_Setup_v1.1.3
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=D:\TroChoi\ChinphaJournal\ChinphaJournal.ico

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "D:\TroChoi\ChinphaJournal\Release_pdf\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ChinphaJournal"; Filename: "{app}\ChinphaJournal.exe"
Name: "{autodesktop}\ChinphaJournal"; Filename: "{app}\ChinphaJournal.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ChinphaJournal.exe"; Description: "Launch ChinphaJournal"; Flags: nowait postinstall skipifsilent