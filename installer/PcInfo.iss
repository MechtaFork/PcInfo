; Установщик «Сведений о ПК» (Inno Setup 6). Собирает tools/build.ps1:
; dotnet publish (self-contained, один файл) -> dist\PcInfo.exe -> этот скрипт.
; Версия - в двух местах: здесь и в src/PcInfo.App/PcInfo.App.csproj (закон ProjectFilesLaws).
; Права: ставится без администратора (в профиль), программа запускается asInvoker;
; права администратора - только кнопкой «Перезапустить от администратора» в самой программе.

#define MyAppName "PC Info"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "PC Info"
#define MyAppExeName "PcInfo.exe"

[Setup]
AppId={{6E1B4C2A-8F3D-4E57-9A61-2C7D5B8E0F14}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\PC Info
DefaultGroupName=PC Info
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=PcInfo-Setup-{#MyAppVersion}
SetupIconFile=..\src\PcInfo.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "..\dist\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
