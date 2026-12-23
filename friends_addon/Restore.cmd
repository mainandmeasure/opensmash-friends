@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0restore.ps1"
set "CODE=%errorlevel%"
pause
exit /b %CODE%
