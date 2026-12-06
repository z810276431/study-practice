@echo off
chcp 65001 >nul
setlocal
rem Sysnative lets a 32-bit launcher use 64-bit Windows PowerShell.
set "KOKORO_POWERSHELL=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "KOKORO_POWERSHELL=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%KOKORO_POWERSHELL%" (
  echo [安装失败] 找不到 Windows PowerShell 5.1，请使用 Windows 10/11 x64。
  set "KOKORO_EXIT=1"
  goto finish
)
"%KOKORO_POWERSHELL%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-kokoro.ps1" %*
set "KOKORO_EXIT=%errorlevel%"

:finish
rem Explorer supplies the full script path; keep its window open.
if /i "%~0"=="%~f0" (
  echo.
  echo 按任意键关闭窗口。
  pause >nul
)
exit /b %KOKORO_EXIT%
