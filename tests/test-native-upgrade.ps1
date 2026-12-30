# Exercise the production preview install handoff with two windowless fixtures.
# Only Kernel32, WinHTTP, BCrypt and version APIs are linked by the fixtures.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$work=Join-Path $PSScriptRoot ('verify\upgrade-check-'+[guid]::NewGuid().ToString('N'))
$cache=Join-Path $work 'QigeLauncher-Rust\updates'
[void][IO.Directory]::CreateDirectory($cache)
$rust=if($env:QIGE_RUST_CACHE){$env:QIGE_RUST_CACHE}else{"$env:LOCALAPPDATA\QigeBuildCache\rust-1.85.1"}
$llvm=if($env:QIGE_GENIE_CACHE){$env:QIGE_GENIE_CACHE}else{"$env:LOCALAPPDATA\QigeBuildCache\genie"}
$rc="$rust\bin\rustc.exe"
$cc="$llvm\llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32"
if(!(Test-Path $rc)){$rc='rustc.exe'}
if(!(Test-Path "$cc-clang.exe")){$cc='x86_64-w64-mingw32'}
$driver=@'
#![allow(dead_code,clashing_extern_declarations)]
mod upgrade;
mod update;
mod win {
    pub type H=isize;
    pub fn wide(s:&str)->Vec<u16>{s.encode_utf16().chain(Some(0)).collect()}
    pub fn string(s:&[u16])->String{
        String::from_utf16_lossy(s.split(|&v|v==0).next().unwrap())
    }
    extern "system"{
        pub fn WaitForSingleObject(event:H,ms:u32)->u32;
        pub fn CloseHandle(h:H)->i32;
    }
    pub fn tip(_:H,msg:&str){let _=std::fs::write("failure",msg);}
}
#[no_mangle]
pub extern "C" fn main()->i32{
    let dir=std::env::current_dir().unwrap();
    if !dir.file_name().unwrap().to_string_lossy().starts_with("upgrade-check-")
        || std::env::var_os("LOCALAPPDATA").as_deref()!=Some(dir.as_os_str())
        || dir.parent().unwrap().file_name().unwrap()!="verify" { return 2; }
    let exe=std::env::current_exe().unwrap();
    let target=dir.join("Qige-Rust.exe");
    let cache=dir.join("QigeLauncher-Rust").join("updates");
    if exe!=target && exe.parent()!=Some(cache.as_path()) {return 3;}
    let a:Vec<_>=std::env::args().collect();
    match a.get(1).map(String::as_str){
        Some("--fixture") if exe==target => {
            let Ok(hash)=std::fs::read_to_string("expected") else{return 4};
            if hash.len()!=64 || !hash.bytes().all(|c|c.is_ascii_hexdigit()){return 5;}
            let stage=cache.join(format!("{hash}.exe"));
            match update::fixture(&stage, hash){
                Ok(())=>0,Err(e)=>{win::tip(0,e);6}
            }
        }
        Some("--install-preview") if exe.parent()==Some(cache.as_path()) => update::installer().unwrap_or(7),
        Some("--updated-preview") if exe==target => {
            if update::installer().is_some(){return 8;}
            for _ in 0..100 {
                if std::fs::read_dir(&cache).unwrap().next().is_none(){
                    std::fs::write("updated",update::digest(&exe).unwrap()).unwrap();
                    return 0;
                }
                std::thread::sleep(std::time::Duration::from_millis(50));
            }
            9
        }
        _=>10
    }
}
'@
$entry=@'

pub fn fixture(stage:&Path,hash:String)->Result<()>{
    let r=Release{tag:preview_identity(stage)?,hash,size:fs::metadata(stage).map_err(|_|IO)?.len(),parts:vec![],source:0};
    install::launch(stage,&r)
}
'@
$target=Join-Path $work 'Qige-Rust.exe'
$next=Join-Path $work 'new.exe'
$official=Join-Path $work 'Qige.exe'
[IO.File]::WriteAllText($official,'official-stays')
[IO.File]::WriteAllText("$work\driver.rs",$driver)
[IO.File]::WriteAllText("$work\update.rs",[IO.File]::ReadAllText("$root\src\native\update.rs")+$entry)
Copy-Item -LiteralPath "$root\src\upgrade.rs" -Destination "$work\upgrade.rs"
$resource=[IO.File]::ReadAllText("$root\src\native\app.rc") -replace '(?m)^\d+ (?:ICON|24) .*$', ''
& $rc "$work\driver.rs" --crate-name fixture --edition=2021 --target x86_64-pc-windows-gnu --crate-type=staticlib -C opt-level=1 -C panic=abort -o "$work\test.a"
if($LASTEXITCODE){throw 'Failed to compile updater fixture'}
foreach($name in $target,$next){
    $res=if($name -eq $target){$resource -replace '("ProductVersion",\s*")[^"]+"','${1}0.0.1"'}else{$resource}
    [IO.File]::WriteAllText("$work\test.rc",$res)
    & "$cc-windres.exe" --codepage=65001 -i "$work\test.rc" -O coff -o "$work\test.res"
    if($LASTEXITCODE){throw 'Failed to compile fixture metadata'}
    & "$cc-clang.exe" -mwindows -static '-Wl,--no-insert-timestamp,--gc-sections' -s "$work\test.res" "$work\test.a" -ladvapi32 -lbcrypt -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -lwinhttp -lversion -o $name
    if($LASTEXITCODE){throw 'Failed to link updater fixture'}
}
if((Get-Item $target).VersionInfo.ProductVersion -ne '0.0.1'){throw 'Fixture identity mismatch'}
$hash=(Get-FileHash -LiteralPath $next).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$work\expected",$hash)
Move-Item -LiteralPath $next -Destination "$cache\$hash.exe"
$si=[Diagnostics.ProcessStartInfo]::new($target,'--fixture')
$si.UseShellExecute=$false
$si.WindowStyle='Hidden'
$si.CreateNoWindow=$true
$si.WorkingDirectory=$work
$si.EnvironmentVariables['LOCALAPPDATA']=$work
$job=[Diagnostics.Process]::Start($si)
if(!$job.WaitForExit(20000) -or $job.ExitCode -ne 0){throw "Fixture failed, check $work"}
for($i=0;$i -lt 180;$i++){
    if(Test-Path "$work\updated"){break}
    if(Test-Path "$work\failure"){throw [IO.File]::ReadAllText("$work\failure")}
    Start-Sleep -Milliseconds 100
}
if([IO.File]::ReadAllText("$work\updated") -ne $hash -or (Get-FileHash -LiteralPath $target).Hash -ine $hash -or
    [IO.File]::ReadAllText($official) -ne 'official-stays' -or (Get-ChildItem $cache -File) -or
    (Get-ChildItem $work -Filter '*.new')){throw 'Wrong install destination, digest or leftover package'}
"PASS isolated install handoff, restart, digest, cache removal and official sentinel"
$base=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'verify')).Path
$full=(Resolve-Path -LiteralPath $work).Path
if((Split-Path $full -Parent) -eq $base -and (Split-Path $full -Leaf) -cmatch '^upgrade-check-[a-f0-9]{32}$'){
    Start-Sleep -Milliseconds 300
    Remove-Item -LiteralPath $full -Recurse -Force
}
