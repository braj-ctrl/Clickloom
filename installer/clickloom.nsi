; Installs for the current Windows user, so it needs no administrator approval.
Unicode true
!include MUI2.nsh
Name "Clickloom"
OutFile "..\out\Clickloom-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\Clickloom"
RequestExecutionLevel user
SetCompressor /SOLID lzma
!define MUI_FINISHPAGE_RUN "$INSTDIR\Clickloom.exe"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\ADD-THE-EXTENSION.txt"
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"
!define UNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\Clickloom"
!define HOST "NativeMessagingHosts\org.clickloom.bridge"

Section
  SetOutPath "$INSTDIR"
  File /r "..\out\app\*"
  WriteRegStr HKCU "Software\Google\Chrome\${HOST}" "" "$INSTDIR\chrome-host.json"
  WriteRegStr HKCU "Software\Mozilla\${HOST}" "" "$INSTDIR\firefox-host.json"
  CreateShortcut "$SMPROGRAMS\Clickloom.lnk" "$INSTDIR\Clickloom.exe"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "${UNINST}" "DisplayName" "Clickloom"
  WriteRegStr HKCU "${UNINST}" "DisplayVersion" "0.1.0"
  WriteRegStr HKCU "${UNINST}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd

Section Uninstall
  DeleteRegKey HKCU "Software\Google\Chrome\${HOST}"
  DeleteRegKey HKCU "Software\Mozilla\${HOST}"
  DeleteRegKey HKCU "${UNINST}"
  Delete "$SMPROGRAMS\Clickloom.lnk"
  ; Settings, keys and AI models in %LOCALAPPDATA%\Clickloom are kept.
  RMDir /r "$INSTDIR"
SectionEnd
