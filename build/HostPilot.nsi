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
; An update goes where HostPilot already is, also when that isn't the usual folder (NSIS drops the quotes and the file name).
InstallDirRegKey HKCU "${UNINST_KEY}" "UninstallString"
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

; Uninstalling removes the whole folder, so it has to be HostPilot's own: a folder with other things in it, or the one
; that holds the servers, gets a folder inside or the usual place instead.
Function OwnFolder
    StrCmp $INSTDIR "$LOCALAPPDATA\Programs\HostPilot" done
    StrCmp $INSTDIR "$LOCALAPPDATA\HostPilot" 0 other
    StrCpy $INSTDIR "$LOCALAPPDATA\Programs\HostPilot"
    Goto done
  other:
    IfFileExists "$INSTDIR\${APP_EXE}" done
    FindFirst $0 $1 "$INSTDIR\*.*"
  look:
    StrCmp $1 "" empty
    StrCmp $1 "." next
    StrCmp $1 ".." next
    StrCpy $INSTDIR "$INSTDIR\HostPilot"
    Goto empty
  next:
    FindNext $0 $1
    Goto look
  empty:
    FindClose $0
  done:
FunctionEnd

Section "Install"
    Call OwnFolder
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
    IfFileExists "$INSTDIR\servers\*.*" 0 own ; an older version could be put into the folder with the servers: keep those
    RMDir /r "$INSTDIR\wwwroot"
    Delete "$INSTDIR\*.exe"
    Delete "$INSTDIR\*.dll"
    Goto gone
  own:
    RMDir /r "$INSTDIR"
  gone:
    Delete "$SMPROGRAMS\${APP_NAME}.lnk"
    Delete "$DESKTOP\${APP_NAME}.lnk"
    DeleteRegKey HKCU "${UNINST_KEY}"
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "HostPilot"
SectionEnd
