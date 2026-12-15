; Inno Setup 6 script for Asterism
#define MyAppName "Asterism"
#define MyAppVersion "1.1.3"
#define MyAppPublisher "Umbra"
#define MyAppExeName "Asterism.exe"

[Setup]
; Keep this AppId fixed: upgrades find and replace the installed copy by it.
AppId={{7E8B6C12-9F4A-4C3B-8A1D-2F6E4B9A0C11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
; Always install to the default folder.
UsePreviousAppDir=no
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
; The running app holds this lock (Program.MutexBaseName); setup asks to close it first.
AppMutex=Local\AsterismSingleInstanceMutex
OutputDir=..\..\dist
OutputBaseFilename=AsterismSetup
SetupIconFile=..\Asterism\Assets\asterism.ico
; The app icon on the wizard pages, resized from Assets\AppIcon\asterism-icon-umbra.png (see images\README.md).
; Setup picks the size that fits the display scaling.
WizardSmallImageFile=images\wizard-small-58.png,images\wizard-small-73.png,images\wizard-small-87.png,images\wizard-small-116.png
WizardImageFile=images\wizard-large-128.png,images\wizard-large-160.png,images\wizard-large-192.png,images\wizard-large-256.png
WizardImageStretch=no
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
AppCopyright=Copyright (c) 2026 Umbra (Umbra13-ai)
Compression=lzma2/max
SolidCompression=yes
; "dynamic" follows the Windows light or dark setting.
WizardStyle=modern dynamic

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &Desktop shortcut"; GroupDescription: "Additional shortcuts:"
Name: "autostart"; Description: "Start {#MyAppName} automatically when I sign in to Windows (in system tray)"; GroupDescription: "Startup:"

[Files]
Source: "..\..\dist\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\dist\publish\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\dist\publish\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\docs\GUIDE.md"; DestDir: "{app}"; DestName: "Guide.md"; Flags: ignoreversion
Source: "..\..\docs\SETUP.md"; DestDir: "{app}"; DestName: "Setup.md"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--started-via ""Started from Start Menu"""
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--started-via ""Started from Desktop shortcut"""; Tasks: desktopicon

[Registry]
; Same value name as StartupRegistry.ValueName, so the app's "Start with Windows" switch finds it.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Asterism"; ValueData: """{app}\{#MyAppExeName}"" --tray --started-via ""Started with Windows (tray)"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--started-via ""Started after setup"""; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
; An update started from inside Asterism runs silently; start Asterism again afterwards, as the signed-in user.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--started-via ""Updated to {#MyAppVersion}"""; Flags: nowait runasoriginaluser; Check: WizardSilent
