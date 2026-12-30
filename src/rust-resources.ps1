# Build only. A release embeds a small native DLL, not the compiler or a Rust runtime.
$ErrorActionPreference='Stop'
$cache=$env:QIGE_RUST_CACHE
if(!$cache){$cache=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\rust-1.85.1'}
$source=Join-Path $PSScriptRoot 'process_scan.rs'
$key=(Get-FileHash $source).Hash.Substring(0,16)+(Get-FileHash $PSCommandPath).Hash.Substring(0,16)
$out=Join-Path $cache $key
$dll=Join-Path $out 'Qige.ProcessScan.dll'
$receipt=Join-Path $out 'checksum.txt'
if(!(Test-Path $dll) -or !(Test-Path $receipt) -or (Get-FileHash $dll).Hash -ne [IO.File]::ReadAllText($receipt)){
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
            "$lib/libcore-3c456325284eb8ac.rlib","$lib/libcompiler_builtins-2c5e652ae29bab18.rlib","$lib/librustc_std_workspace_core-0fce1f07cbe774db.rlib"
        }
        if(!($files | Where-Object {!(Test-Path -LiteralPath (Join-Path $cache $_))})){continue}
        $name="$package-1.85.1-$target"
        $inner=if($package -eq 'rustc'){'rustc'}else{"rust-std-$target"}
        $paths=$files | ForEach-Object {"$name/$inner/$_"}
        $archive=Join-Path $out "$name.tar.xz"
        curl.exe -fsSL --retry 3 -o $archive "https://static.rust-lang.org/dist/2025-03-18/$name.tar.xz"
        if($LASTEXITCODE -or (Get-FileHash $archive).Hash -ne $hashes[$package]){throw "Invalid Rust archive: $package"}
        tar.exe -xf $archive -C $cache --strip-components 2 @paths
        if($LASTEXITCODE){throw "Rust extraction failed: $package"}
        [IO.File]::Delete($archive)
    }
    $obj=Join-Path $out 'scan.o'
    & $rustc $source --edition=2021 --crate-type=lib --emit=obj -C opt-level=s -C panic=abort -o $obj | Out-Host
    if($LASTEXITCODE){throw 'Rust process scanner compilation failed'}
    & $linker -nostdlib -shared '-Wl,--no-insert-timestamp,--entry,DllMainCRTStartup,--export-all-symbols' -s $obj -lkernel32 -lmsvcrt -o $dll | Out-Host
    if($LASTEXITCODE){throw 'Rust process scanner link failed'}
    [IO.File]::WriteAllText($receipt,(Get-FileHash $dll).Hash)
}
"/resource:$dll,Qige.ProcessScan.dll"
