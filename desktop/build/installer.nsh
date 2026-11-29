; =============================================================================
; BlackboxDiag — Windows NSIS Custom Installer Hook (SRS Section 4 NFR)
; Automatically configures Windows Registry CrashControl for Small Memory Dump
; (Minidump) and disables automatic reboot on BSOD to ensure complete dump commit.
; =============================================================================

!macro customInstall
  ; Set HKLM\SYSTEM\CurrentControlSet\Control\CrashControl
  ; CrashDumpEnabled = 3 (Small Memory Dump / Minidump)
  WriteRegDWORD HKLM "SYSTEM\CurrentControlSet\Control\CrashControl" "CrashDumpEnabled" 3
  ; AutoReboot = 0 (Disable automatic reboot on system failure)
  WriteRegDWORD HKLM "SYSTEM\CurrentControlSet\Control\CrashControl" "AutoReboot" 0
  ; MinidumpDir = %SystemRoot%\Minidump
  WriteRegExpandStr HKLM "SYSTEM\CurrentControlSet\Control\CrashControl" "MinidumpDir" "%SystemRoot%\Minidump"
  ; LogEvent = 1, Overwrite = 1
  WriteRegDWORD HKLM "SYSTEM\CurrentControlSet\Control\CrashControl" "LogEvent" 1
  WriteRegDWORD HKLM "SYSTEM\CurrentControlSet\Control\CrashControl" "Overwrite" 1
!macroend
