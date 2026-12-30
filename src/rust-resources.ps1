# Windows x64. The desktop library and the crash recovery helper ship inside Qige.exe.
param([string]$GuardTest,[switch]$CoreOnly)
$ErrorActionPreference='Stop'
$cache=$env:QIGE_RUST_CACHE
if(!$cache){$cache=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\rust-1.85.1'}
$sources=Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.rs' | Sort-Object Name
$inputs=@((Get-FileHash $PSCommandPath).Hash)+@($sources | ForEach-Object { $_.Name+(Get-FileHash $_.FullName).Hash })
$sha=[Security.Cryptography.SHA256]::Create()
try { $key=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($inputs -join '|')))).Replace('-','') }
finally { $sha.Dispose() }
$out=Join-Path $cache $key
$dll=Join-Path $out 'Qige.Core.dll'
$guard=Join-Path $out 'Qige.Guard.exe'
$receipt=Join-Path $out 'checksum.txt'
function Build-Hashes { (Get-FileHash $dll).Hash+(Get-FileHash $guard).Hash }
function Build-RustResources {
    if((Test-Path $dll) -and (Test-Path $guard) -and (Test-Path $receipt) -and
        (Build-Hashes) -eq [IO.File]::ReadAllText($receipt)){return}
    [void][IO.Directory]::CreateDirectory($out)
    $genie=$env:QIGE_GENIE_CACHE
    if(!$genie){$genie=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\genie'}
    $linker=Join-Path $genie 'llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32-clang.exe'
    if(!(Test-Path $linker)){ & (Join-Path $PSScriptRoot 'genie-resources.ps1') | Out-Null }
    $rustc=Join-Path $cache 'bin\rustc.exe'
    $target='x86_64-pc-windows-gnu'
    $lib="lib/rustlib/$target/lib"
    $hashes=[ordered]@{
        'rustc'='f42085c6fba3d4338010645db36626c730217ad840fe4a8725e90f6ddba5f087'
        'rust-std'='ed4b5a41a7c992bb7c8e997f7669c1d0997f25d9ca41eb113d6d9dfb11ddecae'
    }
    foreach($package in $hashes.Keys){
        $files=if($package -eq 'rustc'){
            'bin/rustc.exe','bin/libgcc_s_seh-1.dll','bin/libwinpthread-1.dll','bin/rustc_driver-42db67a2a6008d5f.dll','bin/std-e4b8ea78261a0674.dll'
        }else{
            "$lib/libcore-3c456325284eb8ac.rlib","$lib/libstd-e4b8ea78261a0674.rlib"
        }
        if(!($files | Where-Object {!(Test-Path -LiteralPath (Join-Path $cache $_))})){continue}
        $name="$package-1.85.1-$target"
        $inner=if($package -eq 'rustc'){'rustc'}else{"rust-std-$target"}
        $paths=if($package -eq 'rustc'){$files | ForEach-Object {"$name/$inner/$_"}}else{"$name/$inner/$lib"}
        $archive=Join-Path $out "$name.tar.xz"
        curl.exe -fsSL --retry 3 -o $archive "https://static.rust-lang.org/dist/2025-03-18/$name.tar.xz"
        if($LASTEXITCODE -or (Get-FileHash $archive).Hash -ne $hashes[$package]){throw "Invalid Rust archive: $package"}
        tar.exe -xf $archive -C $cache --strip-components 2 @paths
        if($LASTEXITCODE){throw "Rust extraction failed: $package"}
        [IO.File]::Delete($archive)
    }
    $flags=@('--edition=2021','--crate-type=staticlib','-C','opt-level=3','-C','panic=abort','-C','codegen-units=1','-C','lto=fat')
    foreach($kind in 'qige_core','taskbar_guard'){
        $obj=Join-Path $out "$kind.a"
        & $rustc (Join-Path $PSScriptRoot "$kind.rs") @flags -o $obj | Out-Host
        if($LASTEXITCODE){throw "Rust compilation failed: $kind"}
        if($kind -eq 'qige_core'){
            $def=Join-Path $out 'exports.def'
            $exports=foreach($rs in $sources){
                foreach($symbol in [regex]::Matches([IO.File]::ReadAllText($rs.FullName),'extern "system" fn (qige_\w+)\(')){
                    $symbol.Groups[1].Value
                }
            }
            [IO.File]::WriteAllLines($def,[string[]](@('EXPORTS')+$exports),[Text.Encoding]::ASCII)
            & $linker -shared -static '-Wl,--no-insert-timestamp,--gc-sections' -s $def $obj -lkernel32 -luser32 -lgdi32 -ldwmapi -lshell32 -lshlwapi -lole32 -loleaut32 -lbcrypt -lcomctl32 -lruntimeobject -lpowrprof -lcomdlg32 -ladvapi32 -o $dll | Out-Host
        }else{
            & $linker -mwindows -static '-Wl,--no-insert-timestamp,--gc-sections' -s $obj -luser32 -lshell32 -ladvapi32 -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -o $guard | Out-Host
        }
        if($LASTEXITCODE){throw "Rust link failed: $kind"}
        [IO.File]::Delete($obj)
    }
    [IO.File]::WriteAllText($receipt,(Build-Hashes))
}
# Tests and release builds share the toolchain and intermediate archives.
# Recheck the receipt under the lock before invoking rustc or the linker.
$gate=[Threading.Mutex]::new($false,'Local\Qige.RustBuild.1.85.1')
$held=$false
try {
    try { $held=$gate.WaitOne([TimeSpan]::FromMinutes(10)) }
    catch [Threading.AbandonedMutexException] { $held=$true }
    if(!$held){throw 'Timed out waiting for the Rust build cache'}
    Build-RustResources
} finally {
    if($held){$gate.ReleaseMutex()}
    $gate.Dispose()
}
if($GuardTest){
    $genie=$env:QIGE_GENIE_CACHE
    if(!$genie){$genie=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\genie'}
    $linker=Join-Path $genie 'llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32-clang.exe'
    $fixture=Join-Path $GuardTest 'GuardFixture.a'
    & (Join-Path $cache 'bin\rustc.exe') (Join-Path $PSScriptRoot 'taskbar_guard.rs') --cfg guard_fixture --edition=2021 --crate-type=staticlib -C opt-level=3 -C panic=abort -C codegen-units=1 -C lto=fat -o $fixture | Out-Host
    if($LASTEXITCODE){throw 'Guard test compile failed'}
    & $linker -mwindows -static '-Wl,--no-insert-timestamp,--gc-sections' -s $fixture -luser32 -lshell32 -ladvapi32 -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -o (Join-Path $GuardTest 'GuardFixture.exe') | Out-Host
    if($LASTEXITCODE){throw 'Guard test link failed'}
    [IO.File]::Delete($fixture)
}
"/resource:$dll,Qige.Core.dll"
if(!$CoreOnly){"/resource:$guard,Qige.Guard.exe"}
