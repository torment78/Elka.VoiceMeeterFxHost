#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef RepoRoot
  #define RepoRoot ".."
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\Reworked\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\reworked"
#endif
#define HostName "Elka FX Host for Reworked"
#define HostExe "Elka.VoiceMeeterFxHost.Reworked.exe"

[Setup]
AppId={{A3B72EB1-98BB-483A-8B3B-4C65B57FCB08}
AppName={#HostName}
AppVersion={#AppVersion}
AppPublisher=ElkaSoft
AppPublisherURL=https://github.com/torment78/Elka.VoiceMeeterFxHost
AppUpdatesURL=https://github.com/torment78/Elka.VoiceMeeterFxHost/releases
DefaultDirName={autopf}\ElkaSoft\VoiceMeeter FX Host Reworked
DefaultGroupName=ElkaSoft\{#HostName}
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=ElkaFxHostReworkedSetup-v{#AppVersion}
SetupIconFile={#RepoRoot}\src\app-wpf\Assets\FxHostReworked.ico
UninstallDisplayIcon={app}\{#HostExe}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern dark polar includetitlebar
WizardSizePercent=120,120
DisableWelcomePage=no
WizardImageFile={#RepoRoot}\docs\images\fx-host-vertical.png
WizardSmallImageFile={#RepoRoot}\src\app-wpf\Assets\FxHostReworkedPreview.png
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This installs FX Host for Reworked alongside regular FX Host.%n%nBoth editions can stay installed, but only one can run at a time. Starting the other edition lets you choose which one to run.%n%nReworked keeps a separate copy of your settings.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#HostExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Elka.VoiceMeeterFxHost.Reworked.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Elka.VoiceMeeterFxHost.Reworked.deps.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Elka.VoiceMeeterFxHost.Reworked.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\ElkaVoiceMeeterFxHost.Native.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\ElkaVoiceMeeterFxHost.RealtimeCore.dll"; DestDir: "{app}"; Flags: ignoreversion
; The worker is embedded in Reworked.dll and extracted under its own LocalRoot.

[Icons]
Name: "{autoprograms}\ElkaSoft\{#HostName}"; Filename: "{app}\{#HostExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#HostName}"; Filename: "{app}\{#HostExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "ElkaVoiceMeeterFxHostReworked"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\{#HostExe}"; Description: "{cm:LaunchProgram,{#HostName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
#define InstallingReworked
#include "EditionInstallGuard.iss"
