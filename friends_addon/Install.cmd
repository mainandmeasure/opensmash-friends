@echo off
rem Adds Friends to OpenSmash, or replaces the version you have. Run it from any folder: your OpenSmash is found by itself.
rem Your friends list and settings stay.
cd /d "%~dp0"
if not exist update.ps1 (echo Extract the whole ZIP first, then run Install.cmd in the extracted folder. & pause & exit /b 1)
rem (called by update.ps1, which holds the setup's lock until this ends: the window waits for a key only after that)
set "PAUSE=pause"
if "%~1"=="placed" if defined OSF_SETUP set "PAUSE=cd ."
rem (after a failure: one file for the friend who helps, written here and sent by nobody)
set "REP=powershell -NoProfile -ExecutionPolicy Bypass -File report.ps1"
if "%~1"=="placed" goto here
powershell -NoProfile -ExecutionPolicy Bypass -File update.ps1
set "CODE=%errorlevel%"
if %CODE%==10 goto here
if %CODE%==0 (pause & exit /b 0)
%REP%
pause
exit /b %CODE%
:here
set "RUN=powershell -NoProfile -ExecutionPolicy Bypass -File friends.ps1"
%RUN% -Check >nul && goto build
echo The add-on needs Microsoft's free .NET 8 SDK to build. Press a key to install it, or close this window to stop.
pause >nul
winget install --id Microsoft.DotNet.SDK.8 -e
%RUN% -Check || (echo The SDK did not install, so Friends was not built. Run Install.cmd again when it is there. & %REP% & %PAUSE% & exit /b 1)
:build
powershell -NoProfile -ExecutionPolicy Bypass -File update.ps1 -Close || (echo OpenSmash is still open, so Friends was not built. Close it and run Install.cmd again. & %PAUSE% & exit /b 1)
echo Building. This takes a minute or two...
%RUN% -NoStart
set "CODE=%errorlevel%"
if %CODE%==0 goto shortcut
if %CODE%==2 (echo Friends works, but not all of it is in place: see the line above. It is tried again at later starts. & goto shortcut)
if %CODE%==6 (echo. & echo The new Friends was NOT put in place: see the line above, and build.log here. The Friends you had goes on working. & %REP% & %PAUSE% & exit /b 1)
echo.
echo Friends was NOT installed: see the line above, and friends.log and build.log here. Your OpenSmash is as it was.
%REP%
%PAUSE%
exit /b 1
:shortcut
powershell -NoProfile -ExecutionPolicy Bypass -File update.ps1 -Keep || (echo. & echo The new Friends was NOT put in place: the version before could not be put aside, see the line above. & %REP% & %PAUSE% & exit /b 1)
powershell -NoProfile -ExecutionPolicy Bypass -File update.ps1 -Shortcut || echo The desktop shortcut could not be made: friends.ps1 in this folder starts it.
powershell -NoProfile -ExecutionPolicy Bypass -File steam.ps1 -Ask
rem (your friends can be seen online, and invites, messages and calls arrive, on UDP 39421: allow it if Windows asks)
%RUN% || (echo. & echo Friends is installed, but it could not be opened now: see friends.log here. Try the "OpenSmash Friends" shortcut on your desktop. & %REP% & %PAUSE% & exit /b 1)
echo Done. Start the game with the "OpenSmash Friends" shortcut on your desktop.
%PAUSE%
exit /b 0
