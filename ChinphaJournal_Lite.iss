[Setup]
SetupIconFile=.\ChinphaJournal.ico
UninstallDisplayIcon={app}\ChinphaJournal.exe
AppName=ChinphaJournal
AppVersion=1.1.6
AppPublisher=Chảo Chỉn Phà
DefaultDirName={autopf}\ChinphaJournal
DefaultGroupName=ChinphaJournal
OutputDir=.\InstallerOut
OutputBaseFilename=ChinphaJournal_Setup_v1.1.6_Lite
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: ".\PublishLite\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ChinphaJournal"; Filename: "{app}\ChinphaJournal.exe"
Name: "{autodesktop}\ChinphaJournal"; Filename: "{app}\ChinphaJournal.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ChinphaJournal.exe"; Description: "Launch ChinphaJournal"; Flags: nowait postinstall skipifsilent