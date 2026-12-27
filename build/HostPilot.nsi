; HostPilot installer: per-user (no admin), into %LOCALAPPDATA%\Programs\HostPilot.
; Servers are separate processes: closing HostPilot to update never stops them; it re-attaches on start.

!define APP_NAME    "HostPilot"
!ifndef APP_VERSION
  !define APP_VERSION "0.0.0"
!endif
!define APP_EXE     "HostPilot.exe"
!define UNINST_KEY  "Software\Microsoft\Windows\CurrentVersion\Uninstall\HostPilot"

SetCompressor /SOLID lzma
Unicode true
RequestExecutionLevel user

Name        "${APP_NAME}"
OutFile     "..\publish\HostPilot-Setup.exe"
InstallDir  "$LOCALAPPDATA\Programs\HostPilot"
BrandingText "${APP_NAME} ${APP_VERSION}"

!include "MUI2.nsh"
!define MUI_ABORTWARNING
!define MUI_ICON "..\app\HostPilot\hostpilot.ico"
!define MUI_UNICON "..\app\HostPilot\hostpilot.ico"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Section "Install"
    ; /F: a normal close only sends HostPilot to the tray. Servers are separate processes and keep running.
    nsExec::Exec 'taskkill /F /IM "${APP_EXE}"'
    Pop $0
    Sleep 1500
    SetOutPath "$INSTDIR"
    File /r "..\publish\app\*.*"
    CreateShortCut "$SMPROGRAMS\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}"
    CreateShortCut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP_NAME}"
    WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "Playstix"
    WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
    WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
SectionEnd

; Auto-updates run the installer with /S: start the new version afterwards.
Function .onInstSuccess
    IfSilent 0 +2
    Exec '"$INSTDIR\${APP_EXE}"'
FunctionEnd

Section "Uninstall"
    nsExec::Exec 'taskkill /F /IM "${APP_EXE}"'
    Pop $0
    Sleep 1500
    ; Only the program. Servers, worlds and backups in %LOCALAPPDATA%\HostPilot stay.
    RMDir /r "$INSTDIR"
    Delete "$SMPROGRAMS\${APP_NAME}.lnk"
    Delete "$DESKTOP\${APP_NAME}.lnk"
    DeleteRegKey HKCU "${UNINST_KEY}"
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "HostPilot"
SectionEnd
