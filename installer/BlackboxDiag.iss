; =============================================================================
; BlackboxDiag — Inno Setup Script (SRS Section 4: NFR & Deployment)
; Configures Windows Registry CrashControl for Small Memory Dump (Minidump)
; and disables automatic reboot on BSOD to ensure complete dump commit.
; =============================================================================

#define MyAppName "BlackboxDiag"
#define MyAppDisplayName "BlackboxDiag — Hardware Diagnostics & Blackbox Telemetry"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Goodtools Diagnostics Engineering"
#define MyAppExeName "BlackboxDiag.exe"

[Setup]
AppId={{8E7C94A1-64B2-4F55-93D0-BB10D1A60001}
AppName={#MyAppDisplayName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir=..\dist\installer
OutputBaseFilename=BlackboxDiag-Setup-x64-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"
Name: "crashcontrol"; Description: "Configure Windows CrashControl (Small Memory Dump + Disable Auto-Reboot)"; GroupDescription: "Diagnostic System Settings:"

[Files]
Source: "..\dist\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Dirs]
Name: "{commonappdata}\BlackboxDiag\BlackboxLogs"; Permissions: users-modify

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; NFR Section 4: Configure Small Memory Dump (CrashDumpEnabled = 3)
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\CrashControl"; ValueType: dword; ValueName: "CrashDumpEnabled"; ValueData: "3"; Tasks: crashcontrol
; NFR Section 4: Disable automatic reboot so BSOD & dump commit completes cleanly
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\CrashControl"; ValueType: dword; ValueName: "AutoReboot"; ValueData: "0"; Tasks: crashcontrol
; Ensure Minidump directory and event logging are explicitly enabled
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\CrashControl"; ValueType: expandsz; ValueName: "MinidumpDir"; ValueData: "%SystemRoot%\Minidump"; Tasks: crashcontrol
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\CrashControl"; ValueType: dword; ValueName: "LogEvent"; ValueData: "1"; Tasks: crashcontrol
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\CrashControl"; ValueType: dword; ValueName: "Overwrite"; ValueData: "1"; Tasks: crashcontrol

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName} (Administrator)"; Flags: nowait postinstall skipifsilent shellexec
