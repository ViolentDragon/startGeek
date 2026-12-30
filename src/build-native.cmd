@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Standalone x64 Windows build. No dotnet, MSBuild, csc or managed SDK.
set "dest=%~1"
if not defined dest set "dest=%~dp0.."
for %%P in ("%dest%") do set "dest=%%~fP"
if not defined QIGE_RUST_CACHE set "QIGE_RUST_CACHE=%LOCALAPPDATA%\QigeBuildCache\rust-1.85.1"
if not defined QIGE_GENIE_CACHE set "QIGE_GENIE_CACHE=%LOCALAPPDATA%\QigeBuildCache\genie"
if not defined QIGE_SCRCPY_CACHE set "QIGE_SCRCPY_CACHE=%LOCALAPPDATA%\QigeBuildCache\scrcpy"
for %%P in ("%QIGE_SCRCPY_CACHE%") do set "QIGE_SCRCPY_CACHE=%%~fP"
set "QIGE_PHONE_ARCHIVE=%QIGE_SCRCPY_CACHE%\scrcpy-win64-v5.0.1.zip"
if not exist "%QIGE_PHONE_ARCHIVE%" call :download_phone
call :check_phone "%QIGE_PHONE_ARCHIVE%" || exit /b 1
set "cc=%QIGE_GENIE_CACHE%\llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32"
set "rc=%QIGE_RUST_CACHE%\bin\rustc.exe"
if not exist "%rc%" set "rc=rustc.exe"
if not exist "%cc%-clang.exe" set "cc=x86_64-w64-mingw32"
if not exist "%dest%\." mkdir "%dest%"
if not exist "%dest%\." exit /b 1
set "work=%dest%\qige-build-%RANDOM%-%RANDOM%"
mkdir "%work%" || exit /b 1
pushd "%~dp0" || exit /b 1
set "flags=-mwindows"
set "exe=Qige-Rust.exe"
set "checks="
if /i "%~2"=="test" (
  set "flags=-mconsole"
  set "exe=NativeTest.exe"
  set "checks=--cfg native_test"
)
"%cc%-windres.exe" --codepage=65001 -i native\app.rc -O coff -o "%work%\app.res" || goto failed
"%rc%" native\main.rs --crate-name qige_native --edition=2021 --target x86_64-pc-windows-gnu --crate-type=staticlib %checks% -C opt-level=3 -C panic=abort -C lto=fat -C codegen-units=1 -o "%work%\native.a" || goto failed
"%cc%-clang.exe" %flags% -static -Wl,--no-insert-timestamp,--gc-sections -s "%work%\app.res" "%work%\native.a" -luser32 -lgdi32 -lgdiplus -ldwmapi -lmsimg32 -lshell32 -lshlwapi -lcomdlg32 -lcomctl32 -lole32 -loleaut32 -lpowrprof -ladvapi32 -lbcrypt -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -lruntimeobject -liphlpapi -lcfgmgr32 -lwinhttp -lversion -o "%dest%\%exe%" || goto failed
del /q "%work%\native.a" "%work%\app.res"
rmdir "%work%"
popd
echo %dest%\%exe%
exit /b 0
:failed
popd
exit /b 1

:check_phone
"%SystemRoot%\System32\certutil.exe" -hashfile "%~1" SHA256 | "%SystemRoot%\System32\findstr.exe" /i /x "b12a2c4ee8be317422451fc7dcf8ee20a71b5ea7ef9ad73ddd825a25316227a5" >nul
if not errorlevel 1 exit /b 0
echo Missing or invalid scrcpy-win64-v5.0.1.zip. Check QIGE_SCRCPY_CACHE. 1>&2
exit /b 1

:download_phone
if not exist "%QIGE_SCRCPY_CACHE%\." mkdir "%QIGE_SCRCPY_CACHE%" || exit /b 1
set "archive_temp=%QIGE_PHONE_ARCHIVE%.%RANDOM%-%RANDOM%.tmp"
"%SystemRoot%\System32\curl.exe" --proto "=https" --proto-redir "=https" -fsSL --retry 3 --max-time 180 -o "%archive_temp%" "https://github.com/Genymobile/scrcpy/releases/download/v5.0.1/scrcpy-win64-v5.0.1.zip" || goto bad_phone
call :check_phone "%archive_temp%" || goto bad_phone
move /y "%archive_temp%" "%QIGE_PHONE_ARCHIVE%" >nul
exit /b %errorlevel%
:bad_phone
if exist "%archive_temp%" del /q "%archive_temp%"
exit /b 1
