; AudioSwitcher — instalador (Inno Setup 6)
; Gera dist\AudioSwitcher-Setup-<versao>.exe
; Compilar:  ISCC.exe installer\AudioSwitcher.iss   (rodar da raiz do repo)

#define AppName "AudioSwitcher"
#define AppVersion "1.0.0"
#define AppPublisher "Lucas Costa"
#define AppExe "AudioSwitcher.exe"
; chave de abertura dobrada ({{) para o Inno tratar como literal, nao constante
#define AppMutex "Local\AudioSwitcher_{{8E1F4C7A-2B19-44D2-9C3A-7F5E0D6A1B22}"

[Setup]
; AppId identifica o app pro Windows (upgrades/uninstall). NAO mudar entre versoes.
AppId={{B9D2A7E4-3C81-4F6A-9E2D-1A5C8B0F3D77}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoCompany={#AppPublisher}

; Instalacao por-usuario (sem UAC): {autopf} vira %LocalAppData%\Programs,
; combina com o autostart (HKCU) e o config (%APPDATA%) que o app ja usa.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto

; Fecha/impede seguir se o app estiver aberto (mais o taskkill em ssInstall).
AppMutex={#AppMutex}
CloseApplications=yes
RestartApplications=no

OutputDir=..\dist
OutputBaseFilename=AudioSwitcher-Setup-{#AppVersion}
SetupIconFile=..\AudioSwitcher.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "startup"; Description: "Iniciar o {#AppName} junto com o Windows"; GroupDescription: "Inicializacao:"
Name: "desktopicon"; Description: "Criar atalho na Area de Trabalho"; GroupDescription: "Atalhos:"; Flags: unchecked

[Files]
Source: "..\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\AudioSwitcher.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\AudioSwitcher.ico"; Comment: "Troca rapida de saida de som (Ctrl+Alt+S)"
Name: "{group}\Desinstalar o {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\AudioSwitcher.ico"; Tasks: desktopicon

[Registry]
; Autostart opcional — mesma chave/valor/formato que o proprio app usa,
; entao o toggle na bandeja continua refletindo certinho.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AudioSwitcher"; ValueData: """{app}\{#AppExe}"""; Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "Executar o {#AppName} agora"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Fecha o app (tray, sem janela) antes de remover os arquivos.
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im {#AppExe}"; Flags: runhidden; RunOnceId: "KillAudioSwitcher"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\AudioSwitcher"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var ResultCode: Integer;
begin
  // Mata instancia rodando ANTES de copiar arquivos (upgrade sobre app aberto).
  if CurStep = ssInstall then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // Remove o autostart no desinstalar, tenha sido criado pelo instalador ou pela bandeja.
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AudioSwitcher');
end;
