@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Build only the optional release helper. No application assets or downloads.
if "%~1"=="" exit /b 2
set "dest=%~f1"
if not exist "%dest%\." mkdir "%dest%"
if not exist "%dest%\." exit /b 1
if not defined QIGE_RUST_CACHE set "QIGE_RUST_CACHE=%LOCALAPPDATA%\QigeBuildCache\rust-1.85.1"
if not defined QIGE_GENIE_CACHE set "QIGE_GENIE_CACHE=%LOCALAPPDATA%\QigeBuildCache\genie"
set "rc=%QIGE_RUST_CACHE%\bin\rustc.exe"
set "cc=%QIGE_GENIE_CACHE%\llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32-clang.exe"
if not exist "%rc%" set "rc=rustc.exe"
if not exist "%cc%" set "cc=x86_64-w64-mingw32-clang.exe"
set "output=%dest%\Qige-Delta.exe"
set "delta_tmp=%dest%\qige-delta-%RANDOM%-%RANDOM%"
mkdir "%delta_tmp%" || exit /b 1
"%rc%" "%~dp0native\delta.rs" --crate-name qige_delta --edition=2021 --target x86_64-pc-windows-gnu --crate-type=staticlib -C opt-level=2 -C panic=abort -C codegen-units=1 -o "%delta_tmp%\delta.a" || goto failed
"%cc%" -mconsole -static -Wl,--no-insert-timestamp,--gc-sections -s "%delta_tmp%\delta.a" -ladvapi32 -lbcrypt -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -o "%output%" || goto failed
set "result=0"
goto cleanup
:failed
set "result=1"
:cleanup
if exist "%delta_tmp%\delta.a" del /q "%delta_tmp%\delta.a"
rmdir "%delta_tmp%"
exit /b %result%
