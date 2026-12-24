@echo off
setlocal
cd /d "%~dp0"
if not exist setup.ps1 (echo Extract the whole ZIP first. & pause & exit /b 1)
if not exist window.ps1 (echo Extract the whole ZIP first. & pause & exit /b 1)
set "MODE="
if /i "%~1"=="placed" if defined OSF_SETUP set "MODE=-Placed"
powershell.exe -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "%~dp0setup.ps1" %MODE%
exit /b %errorlevel%
