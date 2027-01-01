; DeskLattice Inno Setup 6 Installer Script (10-Language International Edition)
; Per-user Medium-Integrity install (no UAC elevation required) with desktop-recovery safety hooks.

#ifndef AppVersion
  #define AppVersion "0.2.0-preview.22"
#endif
#ifndef AppVersionNumeric
  #define AppVersionNumeric "0.2.0.22"
#endif
#ifndef SourceDir
  #error SourceDir must be defined via /DSourceDir=...
#endif
#ifndef OutputDir
  #error OutputDir must be defined via /DOutputDir=...
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "DeskLattice-" + AppVersion + "-win-x64-Setup-unsigned"
#endif
#ifndef IconFile
  #define IconFile "..\src\DeskFlow\DeskFlow.ico"
#endif
#ifndef LicenseFile
  #define LicenseFile "..\LICENSE"
#endif

[Setup]
AppId={{7E8E6E4A-4B5C-4D9E-9A2F-8C1F4D2A6B19}
AppName=DeskLattice
AppVerName=DeskLattice {#AppVersion}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersionNumeric}
VersionInfoProductName=DeskLattice
VersionInfoProductVersion={#AppVersionNumeric}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription=DeskLattice Installer
AppPublisher=DeskLattice
DefaultDirName={autopf}\DeskLattice
DefaultGroupName=DeskLattice
AllowNoIcons=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=no
CreateUninstallRegKey=not IsVerifyStage
WizardStyle=modern
ShowLanguageDialog=auto
Compression=lzma2
SolidCompression=yes
SetupIconFile={#IconFile}
LicenseFile={#LicenseFile}
UninstallDisplayIcon={app}\DeskLattice.exe
UninstallDisplayName=DeskLattice
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}

[Languages]
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "chinesetraditional"; MessagesFile: "Languages\ChineseTraditional.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "portuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
; English (en-US)
english.CreateDesktopIcon=Create a desktop shortcut
english.AdditionalIcons=Shortcuts:
english.AdditionalOptions=Startup options:
english.EnableAutoStart=Start DeskLattice automatically when Windows starts
english.LaunchProgram=Launch %1
english.RestoreDesktopShortcut=Restore Native Desktop
english.UninstallShortcut=Uninstall DeskLattice
english.RemoveUserDataPrompt=Also remove your desktop layouts, lyrics cache, and settings?%n%nChoose No to keep your configuration (%APPDATA%\DeskFlow and %LOCALAPPDATA%\DeskLattice) for future reinstalls.

; Japanese (ja-JP)
japanese.CreateDesktopIcon=デスクトップショートカットを作成
japanese.AdditionalIcons=ショートカット:
japanese.AdditionalOptions=起動オプション:
japanese.EnableAutoStart=Windows 起動時に DeskLattice を自動起動する
japanese.LaunchProgram=%1 を起動
japanese.RestoreDesktopShortcut=標準デスクトップを復元
japanese.UninstallShortcut=DeskLattice をアンインストール
japanese.RemoveUserDataPrompt=デスクトップ配置、歌詞キャッシュ、設定も削除しますか？%n%n「いいえ」を選ぶと設定（%APPDATA%\DeskFlow および %LOCALAPPDATA%\DeskLattice）を保持します。

; Korean (ko-KR)
korean.CreateDesktopIcon=바탕 화면 바로 가기 만들기
korean.AdditionalIcons=바로 가기:
korean.AdditionalOptions=시작 옵션:
korean.EnableAutoStart=Windows 시작 시 DeskLattice 자동 실행
korean.LaunchProgram=%1 실행
korean.RestoreDesktopShortcut=기본 바탕 화면 복원
korean.UninstallShortcut=DeskLattice 제거
korean.RemoveUserDataPrompt=바탕 화면 레이아웃, 가사 캐시 및 설정도 삭제할까요?%n%n아니요를 선택하면 재설치 시 복원할 수 있도록 설정(%APPDATA%\DeskFlow 및 %LOCALAPPDATA%\DeskLattice)을 유지합니다.

; German (de-DE)
german.CreateDesktopIcon=Desktop-Verknüpfung erstellen
german.AdditionalIcons=Verknüpfungen:
german.AdditionalOptions=Startoptionen:
german.EnableAutoStart=DeskLattice beim Windows-Start automatisch starten
german.LaunchProgram=%1 starten
german.RestoreDesktopShortcut=Standard-Desktop wiederherstellen
german.UninstallShortcut=DeskLattice deinstallieren
german.RemoveUserDataPrompt=Auch Desktop-Layouts, Liedtext-Cache und Einstellungen entfernen?%n%nWählen Sie Nein, um Ihre Konfiguration (%APPDATA%\DeskFlow und %LOCALAPPDATA%\DeskLattice) zu behalten.

; French (fr-FR)
french.CreateDesktopIcon=Créer un raccourci sur le bureau
french.AdditionalIcons=Raccourcis :
french.AdditionalOptions=Options de démarrage :
french.EnableAutoStart=Démarrer DeskLattice automatiquement avec Windows
french.LaunchProgram=Lancer %1
french.RestoreDesktopShortcut=Restaurer le bureau natif
french.UninstallShortcut=Désinstaller DeskLattice
french.RemoveUserDataPrompt=Supprimer aussi vos dispositions, caches de paroles et paramètres ?%n%nChoisissez Non pour conserver votre configuration (%APPDATA%\DeskFlow et %LOCALAPPDATA%\DeskLattice).

; Spanish (es-ES)
spanish.CreateDesktopIcon=Crear un acceso directo en el escritorio
spanish.AdditionalIcons=Accesos directos:
spanish.AdditionalOptions=Opciones de inicio:
spanish.EnableAutoStart=Iniciar DeskLattice automáticamente con Windows
spanish.LaunchProgram=Iniciar %1
spanish.RestoreDesktopShortcut=Restaurar escritorio nativo
spanish.UninstallShortcut=Desinstalar DeskLattice
spanish.RemoveUserDataPrompt=¿Eliminar también diseños de escritorio, caché de letras y ajustes?%n%nElige No para conservar tu configuración (%APPDATA%\DeskFlow y %LOCALAPPDATA%\DeskLattice).

; Brazilian Portuguese (pt-BR)
portuguese.CreateDesktopIcon=Criar atalho na área de trabalho
portuguese.AdditionalIcons=Atalhos:
portuguese.AdditionalOptions=Opções de inicialização:
portuguese.EnableAutoStart=Iniciar o DeskLattice automaticamente com o Windows
portuguese.LaunchProgram=Abrir %1
portuguese.RestoreDesktopShortcut=Restaurar área de trabalho nativa
portuguese.UninstallShortcut=Desinstalar o DeskLattice
portuguese.RemoveUserDataPrompt=Remover também layouts, cache de letras e configurações?%n%nEscolha Não para manter sua configuração (%APPDATA%\DeskFlow e %LOCALAPPDATA%\DeskLattice).

; Russian (ru-RU)
russian.CreateDesktopIcon=Создать ярлык на рабочем столе
russian.AdditionalIcons=Ярлыки:
russian.AdditionalOptions=Параметры запуска:
russian.EnableAutoStart=Запускать DeskLattice автоматически с Windows
russian.LaunchProgram=Запустить %1
russian.RestoreDesktopShortcut=Восстановить стандартный рабочий стол
russian.UninstallShortcut=Удалить DeskLattice
russian.RemoveUserDataPrompt=Также удалить ваши макеты стола, кэш текстов и настройки?%n%nВыберите «Нет», чтобы сохранить конфигурацию (%APPDATA%\DeskFlow и %LOCALAPPDATA%\DeskLattice).

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:EnableAutoStart}"; GroupDescription: "{cm:AdditionalOptions}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\DeskLattice.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\使用说明.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\DeskLattice\DeskLattice"; Filename: "{app}\DeskLattice.exe"
Name: "{autoprograms}\DeskLattice\{cm:RestoreDesktopShortcut}"; Filename: "{app}\DeskLattice.exe"; Parameters: "--restore-native"
Name: "{autoprograms}\DeskLattice\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\DeskLattice"; Filename: "{app}\DeskLattice.exe"; Tasks: desktopicon

[Registry]
; Matches StartupService.cs HKCU Run value name and quoted command format exactly.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "DeskLattice"; ValueData: """{app}\DeskLattice.exe"""; Tasks: autostart

[Run]
Filename: "{app}\DeskLattice.exe"; Description: "{cm:LaunchProgram,DeskLattice}"; Flags: nowait postinstall skipifsilent

[Code]
function HasCliFlag(const Flag: string): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), Flag) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function IsVerifyStage: Boolean;
begin
  Result := HasCliFlag('/VERIFYSTAGE') and WizardSilent;
end;

function InitializeSetup: Boolean;
var
  Choice: Integer;
begin
  Result := True;
  if IsVerifyStage then
    Exit;
  while CheckForMutexes('Local\DeskFlow.Main') do
  begin
    if WizardSilent then
    begin
      Log('DeskLattice is running; aborting silent setup to protect active desktop session.');
      Result := False;
      Exit;
    end;
    Choice := MsgBox(FmtMessage(SetupMessage(msgSetupAppRunningError), ['DeskLattice']), mbError, MB_OKCANCEL);
    if Choice <> IDOK then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): string;
begin
  Result := '';
  if IsVerifyStage and FileExists(ExpandConstant('{app}\DeskLattice.exe')) then
    Result := 'Verify stage must target a fresh empty directory.';
end;

function InitializeUninstall: Boolean;
var
  Choice: Integer;
begin
  Result := True;
  if HasCliFlag('/VERIFYSTAGE') and UninstallSilent then
    Exit;
  while CheckForMutexes('Local\DeskFlow.Main') do
  begin
    if UninstallSilent then
    begin
      Log('DeskLattice is running; aborting silent uninstall to protect active desktop session.');
      Result := False;
      Exit;
    end;
    Choice := MsgBox(FmtMessage(SetupMessage(msgUninstallAppRunningError), ['DeskLattice']), mbError, MB_OKCANCEL);
    if Choice <> IDOK then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

function ExtractExePathFromCommand(const Cmd: string): string;
var
  S: string;
  P: Integer;
begin
  S := Trim(Cmd);
  if Length(S) = 0 then
  begin
    Result := '';
    Exit;
  end;
  if S[1] = '"' then
  begin
    Delete(S, 1, 1);
    P := Pos('"', S);
    if P > 1 then
      Result := Copy(S, 1, P - 1)
    else
      Result := '';
    Exit;
  end;
  P := Pos(' ', S);
  if P > 0 then
    Result := Copy(S, 1, P - 1)
  else
    Result := S;
end;

procedure RemoveOwnedAutoStartEntry;
var
  RawCmd, ConfiguredPath, InstalledPath: string;
begin
  if RegQueryStringValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'DeskLattice', RawCmd) then
  begin
    ConfiguredPath := ExtractExePathFromCommand(RawCmd);
    InstalledPath := ExpandConstant('{app}\DeskLattice.exe');
    if (Length(ConfiguredPath) > 0) and (CompareText(ConfiguredPath, InstalledPath) = 0) then
      RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'DeskLattice');
  end;
end;

procedure RestoreOrphanedDesktopSessionIfNeeded;
var
  ExePath, StateFile: string;
  ResultCode: Integer;
begin
  if HasCliFlag('/VERIFYSTAGE') then
    Exit;
  ExePath := ExpandConstant('{app}\DeskLattice.exe');
  StateFile := ExpandConstant('{userappdata}\DeskFlow\session_state.json');
  if FileExists(ExePath) and FileExists(StateFile) then
    Exec(ExePath, '--restore-native', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    RestoreOrphanedDesktopSessionIfNeeded;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppDataDir, LocalFlowDir, LocalLatticeDir: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    RestoreOrphanedDesktopSessionIfNeeded;
    RemoveOwnedAutoStartEntry;
  end
  else if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    AppDataDir := ExpandConstant('{userappdata}\DeskFlow');
    LocalFlowDir := ExpandConstant('{localappdata}\DeskFlow');
    LocalLatticeDir := ExpandConstant('{localappdata}\DeskLattice');
    if DirExists(AppDataDir) or DirExists(LocalFlowDir) or DirExists(LocalLatticeDir) then
    begin
      if MsgBox(ExpandConstant('{cm:RemoveUserDataPrompt}'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        if DirExists(AppDataDir) then DelTree(AppDataDir, True, True, True);
        if DirExists(LocalFlowDir) then DelTree(LocalFlowDir, True, True, True);
        if DirExists(LocalLatticeDir) then DelTree(LocalLatticeDir, True, True, True);
      end;
    end;
  end;
end;