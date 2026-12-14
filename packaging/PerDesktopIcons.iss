#define MyAppName "PerDesktopIcons"
#define MyAppVersion "2.5.0"
#define MyAppPublisher "PerDesktopIcons"
#define MyAppExeName "PerDesktopIcons.exe"

[Setup]
AppId={{B9E7A22A-9D4D-4E9A-9E54-5C4FC0D4D7D1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\PerDesktopIcons
DefaultGroupName={#MyAppName}
OutputDir=..\dist\release
OutputBaseFilename=PerDesktopIcons-Setup
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
WizardStyle=modern
SetupIconFile=..\assets\app-icon.ico
UninstallDisplayIcon={app}\app-icon.ico

[Files]
Source: "..\dist\PerDesktopIcons\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\PerDesktopIcons"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\PerDesktopIcons"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加快捷方式"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent runascurrentuser
