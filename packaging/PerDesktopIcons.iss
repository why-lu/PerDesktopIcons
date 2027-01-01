#define MyAppName "PerDesktopIcons"
#define MyAppVersion "2.8.5"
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
Name: "chinesetraditional"; MessagesFile: "compiler:Languages\ChineseTraditional.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "thai"; MessagesFile: "compiler:Languages\Thai.isl"
Name: "indonesian"; MessagesFile: "compiler:Languages\Indonesian.isl"
Name: "vietnamese"; MessagesFile: "compiler:Languages\Vietnamese.isl"

[CustomMessages]
english.DesktopIconTask=Create a desktop shortcut
english.AdditionalShortcutsGroup=Additional shortcuts:
english.LaunchApp=Launch {#MyAppName}
chinesesimplified.DesktopIconTask=创建桌面快捷方式
chinesesimplified.AdditionalShortcutsGroup=附加快捷方式：
chinesesimplified.LaunchApp=启动 {#MyAppName}
chinesetraditional.DesktopIconTask=建立桌面捷徑
chinesetraditional.AdditionalShortcutsGroup=附加快捷方式：
chinesetraditional.LaunchApp=啟動 {#MyAppName}
japanese.DesktopIconTask=デスクトップにショートカットを作成する
japanese.AdditionalShortcutsGroup=追加のショートカット:
japanese.LaunchApp={#MyAppName} を起動する
korean.DesktopIconTask=바탕 화면에 바로 가기 만들기
korean.AdditionalShortcutsGroup=추가 바로 가기:
korean.LaunchApp={#MyAppName} 실행
spanish.DesktopIconTask=Crear un acceso directo en el escritorio
spanish.AdditionalShortcutsGroup=Accesos directos adicionales:
spanish.LaunchApp=Iniciar {#MyAppName}
french.DesktopIconTask=Créer un raccourci sur le bureau
french.AdditionalShortcutsGroup=Raccourcis supplémentaires :
french.LaunchApp=Lancer {#MyAppName}
german.DesktopIconTask=Desktop-Verknüpfung erstellen
german.AdditionalShortcutsGroup=Zusätzliche Verknüpfungen:
german.LaunchApp={#MyAppName} starten
brazilianportuguese.DesktopIconTask=Criar um atalho na área de trabalho
brazilianportuguese.AdditionalShortcutsGroup=Atalhos adicionais:
brazilianportuguese.LaunchApp=Iniciar {#MyAppName}
russian.DesktopIconTask=Создать ярлык на рабочем столе
russian.AdditionalShortcutsGroup=Дополнительные ярлыки:
russian.LaunchApp=Запустить {#MyAppName}
arabic.DesktopIconTask=إنشاء اختصار على سطح المكتب
arabic.AdditionalShortcutsGroup=اختصارات إضافية:
arabic.LaunchApp=تشغيل {#MyAppName}
italian.DesktopIconTask=Crea un collegamento sul desktop
italian.AdditionalShortcutsGroup=Collegamenti aggiuntivi:
italian.LaunchApp=Avvia {#MyAppName}
turkish.DesktopIconTask=Masaüstü kısayolu oluşturun
turkish.AdditionalShortcutsGroup=Ek kısayollar:
turkish.LaunchApp={#MyAppName} uygulamasını başlatın
thai.DesktopIconTask=สร้างทางลัดบนเดสก์ท็อป
thai.AdditionalShortcutsGroup=ทางลัดเพิ่มเติม:
thai.LaunchApp=เปิด {#MyAppName}
indonesian.DesktopIconTask=Buat pintasan di desktop
indonesian.AdditionalShortcutsGroup=Pintasan tambahan:
indonesian.LaunchApp=Jalankan {#MyAppName}
vietnamese.DesktopIconTask=Tạo lối tắt trên màn hình nền
vietnamese.AdditionalShortcutsGroup=Lối tắt bổ sung:
vietnamese.LaunchApp=Khởi chạy {#MyAppName}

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
function AppLanguageCode(const Lang: String): String;
begin
  if Lang = 'chinesesimplified' then Result := 'zh-CN'
  else if Lang = 'chinesetraditional' then Result := 'zh-TW'
  else if Lang = 'japanese' then Result := 'ja-JP'
  else if Lang = 'korean' then Result := 'ko-KR'
  else if Lang = 'spanish' then Result := 'es-ES'
  else if Lang = 'french' then Result := 'fr-FR'
  else if Lang = 'german' then Result := 'de-DE'
  else if Lang = 'brazilianportuguese' then Result := 'pt-BR'
  else if Lang = 'russian' then Result := 'ru-RU'
  else if Lang = 'arabic' then Result := 'ar-SA'
  else if Lang = 'italian' then Result := 'it-IT'
  else if Lang = 'turkish' then Result := 'tr-TR'
  else if Lang = 'thai' then Result := 'th-TH'
  else if Lang = 'indonesian' then Result := 'id-ID'
  else if Lang = 'vietnamese' then Result := 'vi-VN'
  else Result := 'en-US';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  LangCode: string;
begin
  if CurStep = ssPostInstall then
  begin
    LangCode := AppLanguageCode(ActiveLanguage);
    SaveStringToFile(ExpandConstant('{app}\default-language.txt'), LangCode, False);
  end;
end;
