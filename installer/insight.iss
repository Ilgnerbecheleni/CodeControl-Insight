; Instalador do CodeControl Insight (Inno Setup 6). Uso:
;   dotnet publish src/CodeControl.Insight.Desktop -c Release -r win-x64 --self-contained -o artifacts/app
;   iscc /DAppVersion=1.0.0 installer/insight.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppName "CodeControl Insight"
#define AppExe "CodeControlInsight.exe"

[Setup]
AppId={{7E0B7D0A-6C0B-4B6C-9E0E-3C8C5B1D4A21}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=CodeControl
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\CodeControl\Insight
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts
OutputBaseFilename=CodeControlInsight-{#AppVersion}-Instalador
SetupIconFile=..\src\CodeControl.Insight.Desktop\Assets\insight.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; O aplicativo mantém este mutex enquanto está aberto; assim a atualização não substitui arquivos em uso.
AppMutex=CodeControl.Insight.Main,CodeControl.Insight.Demo

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "firewall"; Description: "Permitir que as placas da rede local se conectem a este computador (recomendado)"; GroupDescription: "Comunicação:"

[Files]
Source: "..\artifacts\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\licencas-de-terceiros.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{#AppName} (demonstração)"; Filename: "{app}\{#AppExe}"; Parameters: "--demo"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; A regra vale só para este programa, só em redes privadas ou de domínio e só para a sub-rede local.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""CodeControl Insight"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""CodeControl Insight"" dir=in action=allow program=""{app}\{#AppExe}"" protocol=TCP profile=private,domain remoteip=localsubnet"; Flags: runhidden; Tasks: firewall
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""CodeControl Insight"""; Flags: runhidden; RunOnceId: "Firewall"
