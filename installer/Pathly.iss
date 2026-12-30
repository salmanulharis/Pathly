; Per-user installer for Pathly, built by publish.ps1 with Inno Setup 6.
; It needs no administrator rights and adds only: the program's own files, a Start menu shortcut, an optional desktop
; shortcut, and an entry in Settings > Apps. No services, startup entries, file types or Explorer extensions.
;
; Expected on the command line: /DVersion=<version> /DSource=<published portable folder> /DOutput=<folder>
; /DTrial builds a copy with an identity of its own, so installing and removing can be tried beside a real installation.

#ifdef Trial
  #define Name "Pathly Trial"
  #define Id "{{7C1D0B0E-5B0C-4E55-9C0B-6E1C5B3F0A02}"
  #define SetupFile "Pathly-" + Version + "-Trial-Setup-x64"
#else
  #define Name "Pathly"
  ; Never change this: it is how a newer version recognises the one it replaces.
  #define Id "{{B7E0C1B4-7C0F-4C67-9A53-2D1B0C8E6F41}"
  #define SetupFile "Pathly-" + Version + "-Setup-x64"
#endif

[Setup]
AppId={#Id}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name} {#Version}
AppPublisher=Pathly
AppPublisherURL=https://salmanulharis.github.io/Pathly/
AppSupportURL=https://github.com/salmanulharis/Pathly/issues
AppUpdatesURL=https://github.com/salmanulharis/Pathly/releases
VersionInfoVersion={#Version}
VersionInfoDescription={#Name} Setup
VersionInfoProductName={#Name}
DefaultDirName={localappdata}\Programs\{#Name}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#Output}
OutputBaseFilename={#SetupFile}
SetupIconFile=..\src\Pathly\Assets\Pathly.ico
WizardSmallImageFile=Pathly-small.bmp
UninstallDisplayIcon={app}\Pathly.exe
UninstallDisplayName={#Name}
#ifdef Trial
Compression=lzma2/fast
#else
Compression=lzma2/max
#endif
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=no
; Offers to close a running Pathly before its files are replaced. It is not started again behind the user's back.
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: desktop; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
; Named one by one, so nothing unexpected is ever installed, and uninstalling removes exactly these.
Source: "{#Source}\Pathly.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\D3DCompiler_47_cor3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\PenImc_cor3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\PresentationNative_cor3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\vcruntime140_cor3.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\wpfgfx_cor3.dll"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#Name}"; Filename: "{app}\Pathly.exe"
Name: "{userdesktop}\{#Name}"; Filename: "{app}\Pathly.exe"; Tasks: desktop

[Run]
Filename: "{app}\Pathly.exe"; Description: "Start {#Name}"; Flags: nowait postinstall skipifsilent unchecked
