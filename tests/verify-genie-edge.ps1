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
$test=@'
#include "dock_genie_renderer.cpp"
#include <cstdio>
using namespace lume::platform::windows::dock_genie;
#define CHECK(x) do { if (!(x)) { std::fprintf(stderr,"Failed at line %d: %s\n",__LINE__,#x); return 1; } } while(0)
int main() {
    MONITORINFO info{sizeof(info),{0,0,2560,1440},{0,43,2560,1440}};
    RECT client{0,43,2560,1438}, bar{0,1438,2560,1498};
    CHECK(QigeEdgeRows(info,client,client,bar,true,false)==2);
    CHECK(QigeEdgeRows(info,client,info.rcWork,bar,true,false)==2);
    CHECK(!QigeEdgeRows(info,client,client,bar,false,true));
    CHECK(!QigeEdgeRows(info,info.rcWork,info.rcWork,bar,true,false));
    info.rcWork.bottom-=2;
    CHECK(!QigeEdgeRows(info,client,client,bar,true,false));
    info.rcWork.bottom+=2;
    client.right/=2;
    CHECK(!QigeEdgeRows(info,client,client,bar,true,false));
    client.right*=2;
    --client.bottom;
    CHECK(!QigeEdgeRows(info,client,client,bar,true,false));
    client=info.rcMonitor;
    --client.bottom;
    OffsetRect(&info.rcMonitor,-2560,-300);
    OffsetRect(&info.rcWork,-2560,-300);
    OffsetRect(&client,-2560,-300);
    CHECK(!QigeEdgeRows(info,client,client,bar,false,true));
    OffsetRect(&bar,-2560,-300);
    CHECK(QigeEdgeRows(info,client,client,bar,false,true)==1);
    for (auto motion:{Motion::Restore,Motion::Launch,Motion::Close,Motion::Zoom}) {
        Packet packet{client,{},0,motion};
        CHECK(!QigeMinimizeEdge(nullptr,packet) && EqualRect(&packet.window,&client));
    }
    ComPtr<ID3DBlob> vs,ps;
    CHECK(SUCCEEDED(D3DCompile(Shader,sizeof(Shader),nullptr,nullptr,nullptr,"vs","vs_4_0",0,0,&vs,nullptr)));
    CHECK(SUCCEEDED(D3DCompile(Shader,sizeof(Shader),nullptr,nullptr,nullptr,"ps","ps_4_0",0,0,&ps,nullptr)));
    std::puts("PASS Genie minimize edge geometry and vertex/pixel shaders");
}
'@
$fixture=Join-Path $Work 'edge.cpp'
[IO.File]::WriteAllText($fixture,$test,[Text.UTF8Encoding]::new($false))
$compiler=Join-Path $cache 'llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32-clang++.exe'
& $compiler -std=c++17 -DUNICODE -D_UNICODE -DWIN32_LEAN_AND_MEAN -DNOMINMAX -D_WIN32_WINNT=0x0A00 -static -I $code -I $module $fixture "$code\core\minimize_animation\minimize_animation.cpp" -luser32 -ld3d11 -ldxgi -ldcomp -ld3dcompiler -ldwmapi -o "$Work\edge.exe"
if ($LASTEXITCODE) { throw 'Genie edge test failed to compile' }
& "$Work\edge.exe"
if ($LASTEXITCODE) { throw 'Genie edge test failed' }
