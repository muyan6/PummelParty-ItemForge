@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo ======================================================
echo   ItemForge Studio - 揍击派对道具管理器 (v2.0.0)
echo ======================================================
set "NEED_BUILD=0"
if not exist "dist\index.html" (
  set "NEED_BUILD=1"
) else (
  powershell -NoProfile -Command "$dist = (Get-Item 'dist\index.html').LastWriteTimeUtc; $src = @(Get-ChildItem -Path 'src' -Recurse -File; Get-Item 'index.html','package.json','vite.config.ts' -ErrorAction SilentlyContinue) | Where-Object { $_.LastWriteTimeUtc -gt $dist }; if ($src.Count -gt 0) { exit 2 }"
  if errorlevel 2 set "NEED_BUILD=1"
)
if "%NEED_BUILD%"=="1" (
  echo [1/2] 检测到前端尚未构建或源码已更新，正在构建前端...
  call pnpm run build
  if errorlevel 1 (
    echo [错误] 前端构建失败，已中止启动。
    pause
    exit /b 1
  )
)
echo [2/2] 正在启动本地服务 http://127.0.0.1:4788 ...
start "" "http://127.0.0.1:4788"
call pnpm run start
pause
