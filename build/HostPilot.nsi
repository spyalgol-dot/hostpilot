; HostPilot installer: per-user (no admin), into %LOCALAPPDATA%\Programs\HostPilot.
; Servers are separate processes: closing HostPilot to update never stops them; it re-attaches on start.

!define APP_NAME    "HostPilot"
!define APP_VERSION "0.1.0"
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
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Section "Install"
    ; Close a running HostPilot so its files can be replaced (servers keep running).
    nsExec::Exec 'taskkill /IM "${APP_EXE}"'
    Pop $0
    Sleep 2000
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

Section "Uninstall"
    nsExec::Exec 'taskkill /IM "${APP_EXE}"'
    Pop $0
    Sleep 1500
    ; Only the program. Servers, worlds and backups in %LOCALAPPDATA%\HostPilot stay.
    RMDir /r "$INSTDIR"
    Delete "$SMPROGRAMS\${APP_NAME}.lnk"
    Delete "$DESKTOP\${APP_NAME}.lnk"
    DeleteRegKey HKCU "${UNINST_KEY}"
SectionEnd
