@echo off
rem test_route.cmd <OpenSmash folder>: builds tests\test_route.c with OpenSmash's own compiler into the temp folder and runs it. No game is started.
if not exist "%~1\deps\llvm\bin\clang-cl.exe" (echo usage: test_route.cmd ^<OpenSmash folder with deps\llvm^> & exit /b 2)
set "OUT=%TEMP%\osf_test_route_%RANDOM%"
set "WHAT=%~2"
if "%WHAT%"=="" set "WHAT=test_route.c"
mkdir "%OUT%"
"%~1\deps\llvm\bin\clang-cl.exe" /nologo /O1 /MT /W3 -D_CRT_SECURE_NO_WARNINGS /winsysroot "%~1\deps\msvc" "%~dp0%WHAT%" "/Fo%OUT%\t.obj" "/Fe%OUT%\t.exe" -fuse-ld=lld /link /incremental:no "/winsysroot:%~1\deps\msvc" || exit /b 1
"%OUT%\t.exe"
set "CODE=%errorlevel%"
rmdir /s /q "%OUT%"
exit /b %CODE%
