; BlankCast Windows x64 NSIS Installer
!include "MUI2.nsh"

!ifndef APP_VERSION
  !define APP_VERSION "1.1.0"
!endif

!ifndef STAGE_DIR
  !error "STAGE_DIR must be defined"
!endif

!ifndef OUT_FILE
  !error "OUT_FILE must be defined"
!endif

!ifdef ICON_FILE
  !define MUI_ICON "${ICON_FILE}"
  !define MUI_UNICON "${ICON_FILE}"
!endif

Unicode true
Name "BlankCast ${APP_VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\BlankCast"
InstallDirRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\BlankCast.App.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch BlankCast"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Section "BlankCast (x64)" SecMain
  SetOutPath "$INSTDIR"
  File /r "${STAGE_DIR}\*.*"

  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\BlankCast"
  CreateShortcut "$SMPROGRAMS\BlankCast\BlankCast.lnk" "$INSTDIR\BlankCast.App.exe"
  CreateShortcut "$SMPROGRAMS\BlankCast\Uninstall BlankCast.lnk" "$INSTDIR\Uninstall.exe"
  CreateShortcut "$DESKTOP\BlankCast.lnk" "$INSTDIR\BlankCast.App.exe"

  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "DisplayName" "BlankCast"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "Publisher" "BlankCast"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "DisplayIcon" "$INSTDIR\BlankCast.App.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast" "NoRepair" 1
SectionEnd

Section "Uninstall"
  Delete "$DESKTOP\BlankCast.lnk"
  Delete "$SMPROGRAMS\BlankCast\BlankCast.lnk"
  Delete "$SMPROGRAMS\BlankCast\Uninstall BlankCast.lnk"
  RMDir "$SMPROGRAMS\BlankCast"

  RMDir /r "$INSTDIR"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlankCast"
SectionEnd
