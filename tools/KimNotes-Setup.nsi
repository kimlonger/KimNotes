Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
CRCCheck force

!include "MUI2.nsh"

!define APP_NAME "小羊便签"
!define APP_PUBLISHER "kimlulu"
!define STARTUP_VALUE "KimNotes.WpfPreview"
!define DIAGNOSTICS_FILE "双击exe无法启动 请尝试双击此脚本检测.cmd"

!ifdef KIMNOTES_TEST_INTEGRATION
    !define INSTALL_NAME "KimNotes-Integration-${KIMNOTES_TEST_INTEGRATION}"
    !define STARTUP_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${INSTALL_NAME}\TestRun"
    !define MENU_FOLDER "${INSTALL_NAME}"
    !define DISPLAY_NAME "${APP_NAME}（安装测试 ${KIMNOTES_TEST_INTEGRATION}）"
    !define DESKTOP_LINK "${INSTALL_NAME}.lnk"
    !define FALLBACK_DESKTOP_LINK "${INSTALL_NAME}-Installed.lnk"
!else
    !define INSTALL_NAME "KimNotes"
    !define STARTUP_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
    !define MENU_FOLDER "${APP_NAME}"
    !define DISPLAY_NAME "${APP_NAME}"
    !define DESKTOP_LINK "${APP_NAME}.lnk"
    !define FALLBACK_DESKTOP_LINK "${APP_NAME}（安装版）.lnk"
!endif
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${INSTALL_NAME}"
!define PREVIOUS_INSTALLS "${UNINSTALL_KEY}\PreviousInstallations"

Name "${DISPLAY_NAME}"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${INSTALL_NAME}"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"
AllowRootDirInstall false

VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=2052 "FileDescription" "${APP_NAME}安装程序"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "FileVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "${APP_NAME}开发者"

!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "为当前 Windows 用户安装小羊便签。您可以选择程序的安装位置，现有便签和设置会保留。"
!define MUI_DIRECTORYPAGE_TEXT_TOP "请选择小羊便签的安装位置。"
; MUI checks Run by default. Skipping it defers cleanup until the first successful launch.
!define MUI_FINISHPAGE_RUN "$INSTDIR\KimNotes.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开小羊便签"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

; The handoff process needs the same runtime files as the installed client.
; The relocation test compares the installed set with the online updater.
!macro RuntimeFiles Action Folder
    ${Action} "${Folder}\KimNotes.exe.config"
    ${Action} "${Folder}\LiteNetLib.dll"
    ${Action} "${Folder}\Newtonsoft.Json.dll"
    ${Action} "${Folder}\KimNotes.exe"
!macroend

!macro PackageFiles Action Folder
    !insertmacro RuntimeFiles ${Action} "${Folder}"
    ${Action} "${Folder}\LICENSE"
    ${Action} "${Folder}\${DIAGNOSTICS_FILE}"
!macroend

Function RequestInstalledAppExit
    DetailPrint "正在请小羊便签保存内容并退出…"
    InitPluginsDir
    SetOutPath "$PLUGINSDIR\handoff"
    !insertmacro RuntimeFiles File "${PAYLOAD_DIR}"
    ExecWait '$\"$PLUGINSDIR\handoff\KimNotes.exe$\" --prepare-install $\"$INSTDIR\KimNotes.exe$\"' $0
FunctionEnd

!macro DefineInstalledAppCheck Prefix AllowHandoff
Function ${Prefix}ConfirmInstalledAppClosed
    Push $0
!if ${AllowHandoff} == 1
    Push $1
    StrCpy $1 0
!endif
retry:
    IfFileExists "$INSTDIR\KimNotes.exe" 0 ready
    ; Probe write access without creating or changing the existing executable.
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\KimNotes.exe", i 0x40000000, i 0, p 0, i 3, i 0x80, p 0) p .r0'
    IntPtrCmp $0 -1 blocked 0 0
    System::Call 'kernel32::CloseHandle(p r0)'
    Goto ready
blocked:
!if ${AllowHandoff} == 1
    StrCmp $1 1 prompt
    StrCpy $1 1
    Call RequestInstalledAppExit
    Goto retry
prompt:
!endif
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "无法更新或移除小羊便签。若便签正在运行，请从系统托盘选择「退出」，然后重试。" /SD IDCANCEL IDRETRY retry
!if ${AllowHandoff} == 1
    Pop $1
!endif
    Pop $0
    SetErrorLevel 1
    Abort
ready:
!if ${AllowHandoff} == 1
    Pop $1
!endif
    Pop $0
FunctionEnd
!macroend

!insertmacro DefineInstalledAppCheck "" 1
!insertmacro DefineInstalledAppCheck "un." 0

!macro DefineReadShortcutTarget Prefix
Function ${Prefix}ReadShortcutTarget
    Exch $0
    Push $1
    Push $2
    Push $3
    Push $4
    StrCpy $4 ""
    ; Load the shortcut using IShellLinkW and IPersistFile without resolving or launching its target.
    System::Call 'ole32::CoCreateInstance(g "{00021401-0000-0000-C000-000000000046}", p 0, i 1, g "{000214F9-0000-0000-C000-000000000046}", *p .r1) i .r2'
    StrCmp $2 0 0 done
    System::Call '$1->0(g "{0000010B-0000-0000-C000-000000000046}", *p .r3) i .r2'
    StrCmp $2 0 0 release_link
    System::Call '$3->5(w r0, i 0) i .r2'
    StrCmp $2 0 0 release_file
    System::Call '$1->3(w .r4, i ${NSIS_MAX_STRLEN}, p 0, i 4) i .r2'
    StrCmp $2 0 release_file
    StrCpy $4 ""
release_file:
    System::Call '$3->2()'
release_link:
    System::Call '$1->2()'
done:
    StrCpy $0 $4
    Pop $4
    Pop $3
    Pop $2
    Pop $1
    Exch $0
FunctionEnd
!macroend

!insertmacro DefineReadShortcutTarget ""
!insertmacro DefineReadShortcutTarget "un."

Function AddDesktopShortcut
    StrCmp $DESKTOP "" done
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
    ReadRegStr $1 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    StrCmp $0 "$DESKTOP\${DESKTOP_LINK}" check_owned
    StrCmp $0 "$DESKTOP\${FALLBACK_DESKTOP_LINK}" 0 choose_name
check_owned:
    StrCmp $1 "" choose_name
    Push $0
    Call ReadShortcutTarget
    Pop $2
    StrCmp $2 "$1\KimNotes.exe" create_link
choose_name:
    DeleteRegValue HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
    StrCpy $0 "$DESKTOP\${DESKTOP_LINK}"
    IfFileExists "$0" 0 create_link
    Push $0
    Call ReadShortcutTarget
    Pop $2
    StrCmp $2 "$INSTDIR\KimNotes.exe" done
    StrCpy $0 "$DESKTOP\${FALLBACK_DESKTOP_LINK}"
    IfFileExists "$0" done
create_link:
    ClearErrors
    CreateShortCut "$0" "$INSTDIR\KimNotes.exe"
    IfErrors done
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DesktopShortcut" "$0"
done:
FunctionEnd

; Only remember a registered install, never directories inferred from shortcuts or processes.
; Keep separate entries for A -> B -> C when the user skipped launching B.
Function RememberPreviousInstall
    DeleteRegValue HKCU "${PREVIOUS_INSTALLS}" "$INSTDIR"
    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    StrCmp $0 "" done
    StrCmp $0 "$INSTDIR" done
    ReadRegStr $1 HKCU "${UNINSTALL_KEY}" "DisplayName"
    StrCmp $1 "${DISPLAY_NAME}" 0 done
    ReadRegStr $1 HKCU "${UNINSTALL_KEY}" "UninstallString"
    StrCmp $1 '$\"$0\uninstall.exe$\"' 0 done

    ; Match both FILETIMEs again before deleting anything. The old path can be reused.
    ClearErrors
    GetFileTime "$0\KimNotes.exe" $2 $3
    GetFileTime "$0\uninstall.exe" $4 $5
    IfErrors done
    IntFmt $2 "%08X" $2
    IntFmt $3 "%08X" $3
    IntFmt $4 "%08X" $4
    IntFmt $5 "%08X" $5
    WriteRegStr HKCU "${PREVIOUS_INSTALLS}" "$0" "$2$3$4$5"

    ; Preserve the user's existing startup choice, even if they defer the first launch.
    ReadRegStr $1 HKCU "${STARTUP_KEY}" "${STARTUP_VALUE}"
    StrCmp $1 '$\"$0\KimNotes.exe$\" --startup' move_startup
    StrCmp $1 '$\"$0\KimNotes.exe$\"' 0 done
move_startup:
    WriteRegStr HKCU "${STARTUP_KEY}" "${STARTUP_VALUE}" '$\"$INSTDIR\KimNotes.exe$\" --startup'
done:
    ClearErrors
FunctionEnd

Section "安装小羊便签"
    SetShellVarContext current
    Call ConfirmInstalledAppClosed
    SetOutPath "$INSTDIR"
    SetOverwrite on
    AllowSkipFiles off
    !insertmacro PackageFiles File "${PAYLOAD_DIR}"

    ClearErrors
    WriteUninstaller "$INSTDIR\uninstall.exe"
    IfErrors 0 +2
    Abort "无法写入卸载程序，请检查安装目录权限后重试。"
    CreateDirectory "$SMPROGRAMS\${MENU_FOLDER}"
    CreateShortCut "$SMPROGRAMS\${MENU_FOLDER}\${APP_NAME}.lnk" "$INSTDIR\KimNotes.exe"
    Call AddDesktopShortcut
    Call RememberPreviousInstall

    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${DISPLAY_NAME}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "${APP_PUBLISHER}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\KimNotes.exe"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\uninstall.exe$\"'
    WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '$\"$INSTDIR\uninstall.exe$\" /S'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
    SetShellVarContext current
    Call un.ConfirmInstalledAppClosed
    SetOutPath "$TEMP"

!ifndef KIMNOTES_TEST_INTEGRATION
    ReadRegStr $0 HKCU "${STARTUP_KEY}" "${STARTUP_VALUE}"
    StrCmp $0 '$\"$INSTDIR\KimNotes.exe$\" --startup' remove_startup
    StrCmp $0 '$\"$INSTDIR\KimNotes.exe$\"' remove_startup keep_startup
remove_startup:
    DeleteRegValue HKCU "${STARTUP_KEY}" "${STARTUP_VALUE}"
keep_startup:
!endif

    ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    StrCmp $0 $INSTDIR 0 keep_registration
    Delete "$SMPROGRAMS\${MENU_FOLDER}\${APP_NAME}.lnk"
    RMDir "$SMPROGRAMS\${MENU_FOLDER}"
    ReadRegStr $1 HKCU "${UNINSTALL_KEY}" "DesktopShortcut"
    StrCmp $1 "$DESKTOP\${DESKTOP_LINK}" check_desktop
    StrCmp $1 "$DESKTOP\${FALLBACK_DESKTOP_LINK}" 0 remove_registration
check_desktop:
    Push $1
    Call un.ReadShortcutTarget
    Pop $2
    StrCmp $2 "$INSTDIR\KimNotes.exe" 0 remove_registration
    Delete "$1"
remove_registration:
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
keep_registration:
    ; Remove only installed files. The profile and any other files stay in place.
    !insertmacro PackageFiles Delete "$INSTDIR"
    Delete "$INSTDIR\uninstall.exe"
    RMDir "$INSTDIR"
SectionEnd
