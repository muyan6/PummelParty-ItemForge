@echo off
setlocal DisableDelayedExpansion
set "EXIT_CODE=0"
if exist "%~dp0uninstall.ps1" goto run
echo [ItemForge] Missing uninstall.ps1. Extract the complete ItemForge package. 1>&2
set "EXIT_CODE=1"
goto done
:run
powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
set "EXIT_CODE=%ERRORLEVEL%"
:done
echo %CMDCMDLINE% | find /i "/c" >nul
if not errorlevel 1 (
  echo.
  if "%EXIT_CODE%"=="0" (
    echo [ItemForge] Done. Press any key to close...
  ) else (
    echo [ItemForge] Failed with exit code %EXIT_CODE%. Press any key to close...
  )
  pause >nul
)
exit /b %EXIT_CODE%
