#define AppVersion GetVersionNumbersString("..\out\Pulse.exe")
[Setup]
AppId={{1F1E783C-BB24-489C-94D7-46EA4EE6C962}
AppName=Пульс
AppVersion={#AppVersion}
AppPublisher=mattherkus
AppPublisherURL=https://github.com/mattherkus/Pulse
AppUpdatesURL=https://github.com/mattherkus/Pulse/releases/latest
DefaultDirName={localappdata}\Programs\Pulse
DefaultGroupName=Пульс
DisableProgramGroupPage=yes
AllowNoIcons=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern dynamic
SetupIconFile=..\src\Pulse.ico
UninstallDisplayIcon={app}\Pulse.exe
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Установка Пульса
OutputDir=..\out
OutputBaseFilename=Pulse-Setup
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=no
RestartApplications=no
AppMutex=Local\PulseDesk-v1

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; Flags: unchecked

[Files]
Source: "..\out\Pulse.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Пульс"; Filename: "{app}\Pulse.exe"
Name: "{autodesktop}\Пульс"; Filename: "{app}\Pulse.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Pulse.exe"; Description: "Запустить Пульс"; Flags: nowait postinstall skipifsilent
