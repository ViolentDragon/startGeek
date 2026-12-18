@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish.ps1" %*
set "publishExit=%errorlevel%"
if "%~1"=="" pause
exit /b %publishExit%
