Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 8
CRCCheck force
!include MUI2.nsh
!include x64.nsh
!include WinVer.nsh
Name "HiProx"
OutFile "${OUTPUT}"
Icon "..\brand\app.ico"
UninstallIcon "..\brand\app.ico"
VIProductVersion "${VER}.0"
VIAddVersionKey "ProductName" "HiProx"
VIAddVersionKey "FileDescription" "HiProx Setup x64"
VIAddVersionKey "LegalCopyright" "LeemonWorks"
VIAddVersionKey "FileVersion" "${VER}.0"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\HiProx7"
!define MUI_ICON "..\brand\app.ico"
!define MUI_UNICON "..\brand\app.ico"
!define MUI_PAGE_HEADER_TEXT "正在准备 HiProx"
!define MUI_PAGE_HEADER_SUBTEXT "正在解压安装向导和运行组件，请稍候。"
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
AutoCloseWindow true
ShowInstDetails nevershow

Function .onInit
 System::Call 'kernel32::CreateMutexW(p 0,i 0,w "HiProx.Bootstrap.LeemonWorks") p.r0 ?e'
 Pop $1
 ${If} $1 == 183
  MessageBox MB_ICONINFORMATION "HiProx 安装向导已经打开，请返回原窗口。"
  Abort
 ${EndIf}
 System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "HiProx.Setup.LeemonWorks") p.r0'
 ${If} $0 != 0
  MessageBox MB_ICONINFORMATION "请先关闭已打开的 HiProx 安装向导。"
  Abort
 ${EndIf}
 ${IfNot} ${RunningX64}
 ${OrIfNot} ${AtLeastWin7}
  MessageBox MB_OK "需要 Windows 7 SP1 x64 或更高版本。"
  Abort
 ${EndIf}
 ${If} ${IsWin7}
 ${AndIfNot} ${AtLeastServicePack} 1
  MessageBox MB_OK "请先安装 Windows 7 SP1。"
  Abort
 ${EndIf}
FunctionEnd

Section
 ClearErrors
 InitPluginsDir
 SetOutPath "$PLUGINSDIR\setup"
 File /r /x *.xml /x *.pdb "${APP}\*.*"
 SetOutPath "$PLUGINSDIR\setup"
 WriteUninstaller "$OUTDIR\Uninstall.exe"
 IfErrors failed
 HideWindow
 ClearErrors
 ExecWait '"$OUTDIR\HiProxWizard.exe"' $0
 IfErrors failed
 StrCmp $0 0 complete
 failed:
 MessageBox MB_ICONSTOP "无法启动安装向导，请确认磁盘空间和 Windows 更新。"
 SetErrorLevel 1
 complete:
 SetOutPath "$TEMP"
SectionEnd

Section "Uninstall"
 ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
 StrCmp $0 "$INSTDIR" +2
 Abort "安装目录不匹配。"
 ClearErrors
 Delete "$INSTDIR\current\HiProx.exe"
 IfErrors 0 +2
 Abort "请先退出 HiProx。"
 !include "${FILES}"
 RMDir "$INSTDIR\current"
 ReadRegStr $1 HKCU "${KEY}" "DesktopLink"
 StrCmp $1 "HiProx.lnk" 0 +2
 Delete "$DESKTOP\HiProx.lnk"
 StrCmp $1 "HiProx (安装版).lnk" 0 +2
 Delete "$DESKTOP\HiProx (安装版).lnk"
 ReadRegStr $1 HKCU "${KEY}" "MenuLink"
 StrCmp $1 "HiProx.lnk" 0 +2
 Delete "$SMPROGRAMS\HiProx.lnk"
 StrCmp $1 "HiProx (安装版).lnk" 0 +2
 Delete "$SMPROGRAMS\HiProx (安装版).lnk"
 StrCmp $1 "" 0 +2
 Delete "$SMPROGRAMS\HiProx (Windows 7).lnk"
 ReadRegStr $1 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "HiProx"
 StrCmp $1 '"$INSTDIR\current\HiProx.exe" --tray' 0 +2
 DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "HiProx"
 DeleteRegKey HKCU "${KEY}"
 Delete "$INSTDIR\Uninstall.exe"
 RMDir "$INSTDIR"
SectionEnd
