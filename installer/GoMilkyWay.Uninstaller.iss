#define AppName "GoMilkyWay Uninstaller"
#define AppExe "GoMilkyWay.Uninstaller.exe"

[Setup]
AppId={{2C949AB1-31C6-43F8-AC4A-511227FEA137}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=GoMilkyWay
AppPublisherURL=https://gomilkyway.com/
AppCopyright=Copyright (c) 2027 Ari Adari
VersionInfoVersion={#NumericVersion}
VersionInfoDescription={#AppName} Setup
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\Desktop\Assets\BetterUninstaller.ico
LicenseFile=installation-terms.txt
PrivilegesRequired=lowest
MinVersion=10.0.22000
ArchitecturesAllowed={#TargetArchitecture}
ArchitecturesInstallIn64BitMode={#TargetArchitecture}
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
Compression=lzma2
SolidCompression=yes

[Tasks]
Name: desktopicon; Description: "Create a &desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent unchecked
