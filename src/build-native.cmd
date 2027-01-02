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
if not defined QIGE_WEBVIEW_CACHE set "QIGE_WEBVIEW_CACHE=%LOCALAPPDATA%\QigeBuildCache\webview"
for %%P in ("%QIGE_WEBVIEW_CACHE%\1.0.2903.40") do set "web=%%~fP"
set "QIGE_WEBVIEW_LOADER=%web%\WebView2Loader.x64.dll"
set "QIGE_WEBVIEW_LICENSE=%web%\WebView2.LICENSE.txt"
if not exist "%QIGE_WEBVIEW_LOADER%" call :download_loader || exit /b 1
if not exist "%QIGE_WEBVIEW_LICENSE%" call :download_loader || exit /b 1
call :verify_loader "%QIGE_WEBVIEW_LOADER%" || exit /b 1
call :verify_license "%QIGE_WEBVIEW_LICENSE%" || exit /b 1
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
set "exe=Qige.exe"
set "entry=native\main.rs"
set "QIGE_VERSION="
set /p QIGE_VERSION=<native\version.rs
if not defined QIGE_VERSION goto failed
set "QIGE_VERSION=%QIGE_VERSION:"=%"
set "resource=--define=QIGE_VERSION=%QIGE_VERSION% --define=QIGE_FILEVERSION=%QIGE_VERSION%.0 --define=QIGE_TUPLE=%QIGE_VERSION:.=,%"
set "checks=--cfg native_desktop"
if /i "%~2"=="assistant" (
  set "entry=native\assistant.rs"
  set "exe=Qige-Upgrade.exe"
  set "resource=%resource% --define=QIGE_HELPER=1"
  set "checks=--cfg native_assistant -A dead-code"
)
if /i "%~2"=="test" (
  set "flags=-mconsole"
  set "exe=NativeTest.exe"
  set "checks=--cfg native_desktop --cfg native_test --cfg guard_fixture"
)
if /i "%~2"=="assistant" goto resources
"%rc%" native\pack_cursors.rs --edition=2021 --target x86_64-pc-windows-gnu --crate-type=staticlib -C panic=abort -C opt-level=1 -o "%work%\pack.a" || goto failed
"%cc%-clang.exe" -mconsole -static -Wl,--gc-sections -s "%work%\pack.a" -ladvapi32 -lbcrypt -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -o "%work%\pack.exe" || goto failed
"%work%\pack.exe" "%work%" || goto failed
del /q "%work%\pack.a"
set "QIGE_CURSOR_INDEX=%work%\cursors.rs"
set "checks=%checks% --cfg packed_cursors"
:resources
"%cc%-windres.exe" --codepage=65001 %resource% -i native\app.rc -O coff -o "%work%\app.res" || goto failed
"%rc%" "%entry%" --crate-name qige_native --edition=2021 --target x86_64-pc-windows-gnu --crate-type=staticlib %checks% -C opt-level=3 -C panic=abort -C lto=fat -C codegen-units=1 -o "%work%\native.a" || goto failed
rem The shell guard and ordinary launches need no network or device stack.
set "delay=-Wl,--delayload=WINHTTP.dll,--delayload=IPHLPAPI.DLL,--delayload=CFGMGR32.dll,--delayload=VERSION.dll,--delayload=WindowsCodecs.dll"
set "libs=-luser32 -lgdi32 -lgdiplus -ldwmapi -lmsimg32 -lshell32 -lshlwapi -lcomdlg32 -lcomctl32 -lole32 -loleaut32 -lpowrprof -ladvapi32 -lbcrypt -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -lruntimeobject -liphlpapi -lcfgmgr32 -lwinhttp -lversion -lwindowscodecs -lshcore -lwintrust -lcrypt32 -ldelayimp"
set "align="
if /i "%~2"=="assistant" goto link
"%cc%-clang.exe" %flags% %delay% -static -Wl,--no-insert-timestamp,--gc-sections -s "%work%\app.res" "%work%\native.a" %libs% -o "%work%\layout.exe" || goto failed
"%work%\pack.exe" "%work%" "%work%\layout.exe" || goto failed
"%cc%-clang.exe" -c "%work%\align.s" -o "%work%\align.o" || goto failed
set align="%work%\align.o"
:link
"%cc%-clang.exe" %flags% %delay% -static -Wl,--no-insert-timestamp,--gc-sections -s "%work%\app.res" "%work%\native.a" %align% %libs% -o "%dest%\%exe%" || goto failed
if exist "%work%\pack.exe" (
  "%work%\pack.exe" "%work%" "%dest%\%exe%" verify || goto failed
  del /q "%work%\layout.exe" "%work%\align.s" "%work%\align.o" "%work%\pack.exe"
)
del /q "%work%\native.a" "%work%\app.res"
if exist "%work%\cursors.rs" del /q "%work%\cursors.rs" "%work%\cursors.zip"
rmdir "%work%"
popd
echo %dest%\%exe%
exit /b 0
:failed
popd
exit /b 1

:verify_loader
"%SystemRoot%\System32\certutil.exe" -hashfile "%~1" SHA256 | "%SystemRoot%\System32\findstr.exe" /i /x "462B36FD1BE6CA9F7563466A89E57C41EF4A4DEF3E0A84FA885D203AEA4A3AAF" >nul
if not errorlevel 1 exit /b 0
echo Missing or invalid x64 WebView2 loader. Check QIGE_WEBVIEW_CACHE. 1>&2
exit /b 1

:verify_license
"%SystemRoot%\System32\certutil.exe" -hashfile "%~1" SHA256 | "%SystemRoot%\System32\findstr.exe" /i /x "0AF8F1B807512AAE39C2AC1AA4D0CAE65CABECB6FD554B8439A5162A0D6ECA55" >nul
if not errorlevel 1 exit /b 0
echo Missing or invalid WebView2 license. Check QIGE_WEBVIEW_CACHE. 1>&2
exit /b 1

:download_loader
if not exist "%web%\." mkdir "%web%" || exit /b 1
set "loader_temp=%web%\loader-%RANDOM%-%RANDOM%"
"%SystemRoot%\System32\curl.exe" --proto "=https" --proto-redir "=https" -fsSL --retry 3 --max-time 120 -o "%loader_temp%.zip" "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.2903.40/microsoft.web.webview2.1.0.2903.40.nupkg" || goto bad_loader
"%SystemRoot%\System32\certutil.exe" -hashfile "%loader_temp%.zip" SHA256 | "%SystemRoot%\System32\findstr.exe" /i /x "EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74" >nul || goto bad_loader
"%SystemRoot%\System32\tar.exe" -xOf "%loader_temp%.zip" runtimes/win-x64/native/WebView2Loader.dll > "%loader_temp%.dll" || goto bad_loader
call :verify_loader "%loader_temp%.dll" || goto bad_loader
"%SystemRoot%\System32\tar.exe" -xOf "%loader_temp%.zip" LICENSE.txt > "%loader_temp%.txt" || goto bad_loader
call :verify_license "%loader_temp%.txt" || goto bad_loader
move /y "%loader_temp%.txt" "%QIGE_WEBVIEW_LICENSE%" >nul || goto bad_loader
move /y "%loader_temp%.dll" "%QIGE_WEBVIEW_LOADER%" >nul || goto bad_loader
del /q "%loader_temp%.zip"
exit /b 0
:bad_loader
if exist "%loader_temp%.txt" del /q "%loader_temp%.txt"
if exist "%loader_temp%.zip" del /q "%loader_temp%.zip"
if exist "%loader_temp%.dll" del /q "%loader_temp%.dll"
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
