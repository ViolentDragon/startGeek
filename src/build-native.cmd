@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Standalone x64 Windows build. No dotnet, MSBuild, csc or managed SDK.
set "dest=%~1"
if not defined dest set "dest=%~dp0.."
for %%P in ("%dest%") do set "dest=%%~fP"
if not defined QIGE_RUST_CACHE set "QIGE_RUST_CACHE=%LOCALAPPDATA%\QigeBuildCache\rust-1.85.1"
if not defined QIGE_GENIE_CACHE set "QIGE_GENIE_CACHE=%LOCALAPPDATA%\QigeBuildCache\genie"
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
"%cc%-windres.exe" -i native\app.rc -O coff -o "%work%\app.res" || goto failed
"%rc%" native\main.rs --crate-name qige_native --edition=2021 --target x86_64-pc-windows-gnu --crate-type=staticlib %checks% -C opt-level=3 -C panic=abort -C lto=fat -C codegen-units=1 -o "%work%\native.a" || goto failed
"%cc%-clang.exe" %flags% -static -Wl,--no-insert-timestamp,--gc-sections -s "%work%\app.res" "%work%\native.a" -luser32 -lgdi32 -lgdiplus -ldwmapi -lmsimg32 -lshell32 -lshlwapi -lcomdlg32 -lcomctl32 -lole32 -loleaut32 -lpowrprof -ladvapi32 -lbcrypt -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -o "%dest%\%exe%" || goto failed
del /q "%work%\native.a" "%work%\app.res"
rmdir "%work%"
popd
echo %dest%\%exe%
exit /b 0
:failed
popd
exit /b 1
