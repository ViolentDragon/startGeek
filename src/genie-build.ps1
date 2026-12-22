# Rebuild the standalone AGPL-3.0 Genie player from the accompanying source.
param([string]$ToolsRoot = $PSScriptRoot, [string]$OutDir = (Join-Path $PSScriptRoot 'bin'), [switch]$TestFixture)
$ErrorActionPreference='Stop'
$version='20261215'
$toolName="llvm-mingw-$version-ucrt-x86_64"
$tools=Join-Path $ToolsRoot $toolName
$archive=Join-Path $ToolsRoot ($toolName+'.zip')
$hash='3a8a99a53ba23f48e8f9c41214e3170a97aeb1b0b7d9dd2eb4e2c514669a2797'
[void][IO.Directory]::CreateDirectory($ToolsRoot)
[void][IO.Directory]::CreateDirectory($OutDir)
if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $hash) {
    curl.exe --http1.1 -fsSL --retry 3 -o $archive "https://github.com/mstorsjo/llvm-mingw/releases/download/$version/$toolName.zip"
    if ($LASTEXITCODE -or (Get-FileHash -LiteralPath $archive).Hash -ne $hash) { throw 'Compiler download or digest failed' }
}
if (!(Test-Path -LiteralPath "$tools\bin\x86_64-w64-mingw32-clang++.exe")) {
    tar.exe -xf $archive -C $ToolsRoot
    if ($LASTEXITCODE) { throw 'Could not expand verified toolchain' }
}
$code=Join-Path $PSScriptRoot 'native-rebuild'
$core=Join-Path $code 'core/minimize_animation/minimize_animation.cpp'
$module=Join-Path $code 'platform/windows/minimize_animation'
$flags=@('-O2','-std=c++17','-DUNICODE','-D_UNICODE','-DWIN32_LEAN_AND_MEAN','-DNOMINMAX','-D_WIN32_WINNT=0x0A00','-DWINVER=0x0A00','-static','-Wl,--no-insert-timestamp','-I',$code)
Push-Location -LiteralPath $module
try {
    foreach ($bits in 64,32) {
        $target=if ($bits -eq 64) {'x86_64'} else {'i686'}
        $compiler=Join-Path $tools "bin\$target-w64-mingw32-clang++.exe"
        if ($TestFixture) {
            & $compiler @flags -municode "$code\tests\unit\minimize_animation_runtime_test.cpp" 'minimize_animation_runtime.cpp' $core '-luser32' '-ladvapi32' '-ldwmapi' '-lpsapi' '-lgdi32' '-o' "$OutDir\fixture$bits.exe" | Out-Host
            if ($LASTEXITCODE) { throw "Fixture $bits build failed" }
            continue
        }
        & $compiler @flags '-shared' 'minimize_animation_hook.cpp' 'minimize_animation_hook.def' $core '-luser32' '-lgdi32' '-ldwmapi' '-ld2d1' '-lshell32' '-ladvapi32' '-lole32' '-loleaut32' '-luuid' '-o' "$OutDir\LumeMinimizeHook$bits.dll" | Out-Host
        if ($LASTEXITCODE) { throw "Animation library $bits build failed" }
        & $compiler @flags '-municode' '-mwindows' 'minimize_animation_host.cpp' 'dock_genie_renderer.cpp' $core '-luser32' '-ladvapi32' '-ld3d11' '-ldxgi' '-ldcomp' '-ld3dcompiler' '-ldwmapi' '-o' "$OutDir\LumeMinimizeHost$bits.exe" | Out-Host
        if ($LASTEXITCODE) { throw "Renderer $bits build failed" }
        if ($bits -eq 64) {
            & $compiler @flags -municode "$PSScriptRoot\GeniePlayer.cpp" 'minimize_animation_runtime.cpp' $core '-luser32' '-ldwmapi' '-lpsapi' '-lgdi32' '-o' "$OutDir\GeniePlayer.exe" | Out-Host
            if ($LASTEXITCODE) { throw 'Player build failed' }
        }
    }
    if (!$TestFixture) { Copy-Item "$tools\LICENSE.TXT" "$OutDir\LLVM-LICENSE.txt" }
} finally { Pop-Location }
