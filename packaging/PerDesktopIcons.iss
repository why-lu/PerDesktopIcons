#define MyAppName "PerDesktopIcons"
#define MyAppVersion "2.8.4"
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
LicenseFile=..\LICENSE
UninstallDisplayIcon={app}\app-icon.ico
ShowLanguageDialog=yes
LanguageDetectionMethod=uilanguage

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
english.DesktopIconTask=Create a desktop shortcut
english.AdditionalShortcutsGroup=Additional shortcuts:
english.LaunchApp=Launch {#MyAppName}
chinesesimplified.DesktopIconTask=创建桌面快捷方式
chinesesimplified.AdditionalShortcutsGroup=附加快捷方式：
chinesesimplified.LaunchApp=启动 {#MyAppName}

[Files]
Source: "..\dist\PerDesktopIcons\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\PerDesktopIcons"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\PerDesktopIcons"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIconTask}"; GroupDescription: "{cm:AdditionalShortcutsGroup}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallDelete]
Type: files; Name: "{app}\default-language.txt"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  LangCode: string;
begin
  if CurStep = ssPostInstall then
  begin
    if ActiveLanguage = 'chinesesimplified' then
      LangCode := 'zh-CN'
    else
      LangCode := 'en-US';
    SaveStringToFile(ExpandConstant('{app}\default-language.txt'), LangCode, False);
  end;
end;
