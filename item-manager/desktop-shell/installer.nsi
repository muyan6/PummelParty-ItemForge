; ItemForge Studio v1.2.4 NSIS Single-File Installer (Unicode)
Unicode true
SetCompressor /SOLID lzma

!include "MUI2.nsh"

!define APP_NAME "ItemForge Studio"
!define APP_VERSION "1.2.4"
!define APP_PUBLISHER "ItemForge"
!define APP_EXE "ItemForgeStudio.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\ItemForgeStudio"

Name "${APP_NAME} v${APP_VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\ItemForgeStudio"
InstallDirRegKey HKCU "${UNINST_KEY}" "InstallLocation"
RequestExecutionLevel user

!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "立即启动 ${APP_NAME}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

Section "MainSection" SEC01
  ; 精准关闭旧版客户端与后端（严禁带 /T 杀进程树，否则从旧客户端内点击更新拉起的安装器会把自己误杀，留下空目录！）
  nsExec::ExecToLog 'taskkill /F /IM ItemForgeStudio.exe'
  nsExec::ExecToLog 'taskkill /F /IM ItemForgeServer.exe'
  Sleep 800

  SetOutPath "$INSTDIR"

  ; 覆盖升级时清除旧版本遗留的明文前端与明文载荷目录
  RMDir /r "$INSTDIR\resources\dist"
  RMDir /r "$INSTDIR\resources\payload"

  File /r "${SOURCE_DIR}\*.*"

  WriteUninstaller "$INSTDIR\uninstall.exe"

  ; 开始菜单与桌面快捷方式
  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\卸载 ${APP_NAME}.lnk" "$INSTDIR\uninstall.exe"
  CreateShortCut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0

  ; 注册 Windows 应用卸载项
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP_NAME} v${APP_VERSION} (揍击派对道具工坊)"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  nsExec::ExecToLog 'taskkill /F /IM ItemForgeStudio.exe'
  nsExec::ExecToLog 'taskkill /F /IM ItemForgeServer.exe'
  Sleep 800

  Delete "$DESKTOP\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\卸载 ${APP_NAME}.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"

  ; 严格按安装包自身部署的白名单逐项删除，严禁 RMDir /r "$INSTDIR" 误删用户非空目录或便携模式 data 目录
  Delete "$INSTDIR\ItemForgeStudio.exe"
  Delete "$INSTDIR\ItemForgeServer.exe"
  Delete "$INSTDIR\WebView2Loader.dll"
  Delete "$INSTDIR\Microsoft.Web.WebView2.Core.dll"
  Delete "$INSTDIR\Microsoft.Web.WebView2.WinForms.dll"
  Delete "$INSTDIR\uninstall.exe"
  RMDir /r "$INSTDIR\resources"
  ; 仅当安装目录已完全为空时才移除空目录本身
  RMDir "$INSTDIR"

  DeleteRegKey HKCU "${UNINST_KEY}"
SectionEnd
