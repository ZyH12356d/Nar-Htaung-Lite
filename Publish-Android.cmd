@echo off
setlocal
pushd "%~dp0" || exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\Publish-Android.ps1" %*
set "result=%errorlevel%"
popd
if not "%result%"=="0" echo Publish failed. No new release was exported.
if not defined CI pause
exit /b %result%
