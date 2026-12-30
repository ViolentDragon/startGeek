# Headless regression test. No desktop windows, player or input are needed.
param([string]$Package,[string]$Work)
$ErrorActionPreference='Stop'
if (!$Package) {
    $resource=& "$PSScriptRoot\..\src\genie-resources.ps1"
    $Package=$resource.Substring('/resource:'.Length).Split(',')[0]
}
if (!$Work) { $Work=Join-Path $PSScriptRoot ('verify\edge-'+[Guid]::NewGuid().ToString('N')) }
$cache=$env:QIGE_GENIE_CACHE
if (!$cache) { $cache=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\genie' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($Package,$Work)
$code=Join-Path $Work 'source\native-rebuild'
$module=Join-Path $code 'platform\windows\minimize_animation'
$renderer=[IO.File]::ReadAllText((Join-Path $module 'dock_genie_renderer.cpp'))
if ($renderer -match 'edgeRows|QigeMinimizeEdge|packet\.window\.bottom\s*=' -or
    !$renderer.Contains('relative(packet.window,a->constants.window)')) {
    throw 'The minimize animation must use the original window rectangle.'
}
if ($renderer -notmatch 'ShowWindow\(a->ghost,SW_SHOWNOACTIVATE\);\s*if \(packet.motion==Motion::Minimize\) DwmFlush\(\);\s*a->start=Clock::now\(\);') {
    throw 'Minimize must present the visible first frame before starting the clock.'
}
$test=@'
#include "dock_genie_renderer.cpp"
#include <cstdio>
#include <cstring>
using namespace lume::platform::windows::dock_genie;
#define CHECK(x) do { if (!(x)) { std::fprintf(stderr,"Failed at line %d: %s\n",__LINE__,#x); return 1; } } while(0)
int main() {
    static_assert(sizeof(Constants)==64,"Scene constant buffer size");
    CHECK(std::strstr(Shader,"picture.Sample(linearClamp,v.uv)"));
    CHECK(std::strstr(Shader,"if (squareStart>.5) radius*=ease(progress/.12);"));
    ComPtr<ID3DBlob> vs,ps;
    CHECK(SUCCEEDED(D3DCompile(Shader,sizeof(Shader),nullptr,nullptr,nullptr,"vs","vs_4_0",0,0,&vs,nullptr)));
    CHECK(SUCCEEDED(D3DCompile(Shader,sizeof(Shader),nullptr,nullptr,nullptr,"ps","ps_4_0",0,0,&ps,nullptr)));
    std::puts("PASS Genie original snapshot, minimize handoff and vertex/pixel shaders");
}
'@
$fixture=Join-Path $Work 'edge.cpp'
[IO.File]::WriteAllText($fixture,$test,[Text.UTF8Encoding]::new($false))
$compiler=Join-Path $cache 'llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32-clang++.exe'
& $compiler -std=c++17 -DUNICODE -D_UNICODE -DWIN32_LEAN_AND_MEAN -DNOMINMAX -D_WIN32_WINNT=0x0A00 -static -I $code -I $module $fixture "$code\core\minimize_animation\minimize_animation.cpp" -luser32 -ld3d11 -ldxgi -ldcomp -ld3dcompiler -ldwmapi -o "$Work\edge.exe"
if ($LASTEXITCODE) { throw 'Genie edge test failed to compile' }
& "$Work\edge.exe"
if ($LASTEXITCODE) { throw 'Genie edge test failed' }
