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
!define MUI_BGCOLOR "FAF8F1"
!define MUI_TEXTCOLOR "26392F"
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

; The WPF wizard is not available during bootstrap failures.
!macro SetupNotice title body icon
 ${IfNot} ${Silent}
  StrCpy $8 -1
  System::Call 'comctl32::TaskDialog(p 0,p 0,w "HiProx 安装向导",w "${title}",w "${body}",i 1,p ${icon},p 0)i.r8'
  ${If} $8 != 0
   MessageBox MB_OK "${title}$\r$\n${body}"
  ${EndIf}
 ${Else}
  SetErrorLevel 1
 ${EndIf}
!macroend

Function .onInit
 ${If} ${Silent}
 ${AndIf} $INSTDIR == ""
  ; NSIS clears invalid /D paths before .onInit. Do not repair another location instead.
  System::Call 'kernel32::GetCommandLineW() p.r2'
  System::Call 'shlwapi::StrStrIW(p r2, w " /D=") p.r3'
  ${If} $3 != 0
   SetSilent silent
   SetErrorLevel 1
   Quit
  ${EndIf}
 ${EndIf}
 System::Call 'kernel32::CreateMutexW(p 0,i 0,w "HiProx.Bootstrap.LeemonWorks") p.r0 ?e'
 Pop $1
 ${If} $1 == 183
  ${If} ${Silent}
   SetErrorLevel 2
   Abort
  ${EndIf}
  StrCpy $2 0
  ${Do}
   Call ActivateWizard
   ${If} $0 != 0
    SetErrorLevel 0
    Abort
   ${EndIf}
   Sleep 200
   IntOp $2 $2 + 1
  ${LoopUntil} $2 >= 150
  !insertmacro SetupNotice "安装向导正在准备" "请返回已打开的 HiProx 安装窗口，无需重复启动。" 65533
  Abort
 ${EndIf}
 ${IfNot} ${Silent}
  Call ActivateWizard
  ${If} $0 != 0
   SetErrorLevel 0
   Abort
  ${EndIf}
 ${EndIf}
 ${IfNot} ${RunningX64}
 ${OrIfNot} ${AtLeastWin7}
  !insertmacro SetupNotice "当前系统不受支持" "HiProx 需要 64 位 Windows 7 SP1 或更高版本。" 65535
  Abort
 ${EndIf}
 ${If} ${IsWin7}
 ${AndIfNot} ${AtLeastServicePack} 1
  !insertmacro SetupNotice "需要 Windows 7 SP1" "请先安装 Windows 7 Service Pack 1，再重新运行安装向导。" 65535
  Abort
 ${EndIf}
FunctionEnd

Function ActivateWizard
 System::Call 'kernel32::OpenEventW(i 0x2,i 0,w "HiProx.Setup.Activate.LeemonWorks") p.r0'
 ${If} $0 != 0
  System::Call 'kernel32::SetEvent(p r0) i.r1'
  System::Call 'kernel32::CloseHandle(p r0)'
  StrCpy $0 $1
 ${EndIf}
FunctionEnd

Section
 ClearErrors
 InitPluginsDir
 SetOutPath "$PLUGINSDIR\setup"
 File /r /x *.xml /x *.pdb "${APP}\*.*"
 SetOutPath "$PLUGINSDIR\setup"
 WriteUninstaller "$OUTDIR\Uninstall.exe"
 IfErrors wizard_failed
 HideWindow
 ClearErrors
 ${IfNot} ${Silent}
  ExecWait '"$OUTDIR\HiProxWizard.exe"' $0
 ${ElseIf} $INSTDIR == ""
  ExecWait '"$OUTDIR\HiProxWizard.exe" --silent' $0
 ${Else}
  ; NSIS parses the final /D= argument. Keep trailing slashes away from the closing quote.
  StrCpy $1 "$INSTDIR" 1 -1
  ${If} $1 == "\"
   StrCpy $INSTDIR "$INSTDIR."
  ${EndIf}
  ExecWait '"$OUTDIR\HiProxWizard.exe" --silent --installto "$INSTDIR"' $0
 ${EndIf}
 IfErrors wizard_failed
 SetErrorLevel $0
 StrCmp $0 0 install_done
 IfSilent install_done
 wizard_failed:
 !insertmacro SetupNotice "无法启动安装向导" "请检查磁盘空间和 Windows 更新，然后重新运行安装包。" 65534
 SetErrorLevel 1
 install_done:
 SetOutPath "$TEMP"
SectionEnd

Section "Uninstall"
 ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
 StrCmp $0 "$INSTDIR" +2
 Abort "安装目录不匹配。"
 ClearErrors
 ReadRegStr $1 HKLM "SYSTEM\CurrentControlSet\Services\HiProxTun" "ImagePath"
 StrCmp $1 "" tun_removed
 ClearErrors
 ExecShellWait "runas" "$INSTDIR\current\HiProxService.exe" "remove" SW_HIDE $2
 IfErrors tun_error
 IntCmp $2 0 tun_removed
 tun_error:
 Abort "无法移除 HiProx 网络服务，请先在诊断页卸载服务。"
 tun_removed:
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
