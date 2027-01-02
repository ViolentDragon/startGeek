# Two synthetic, windowless native fixtures exercise the production handoff
# on a private desktop. They never run a launcher or request a download.
[CmdletBinding()]
param([switch]$CompileOnly)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$work=Join-Path $PSScriptRoot ('verify\upgrade-check-'+[guid]::NewGuid().ToString('N'))
$cache=Join-Path $work 'QigeLauncher\updates'
[void][IO.Directory]::CreateDirectory($cache)
$rust=if($env:QIGE_RUST_CACHE){$env:QIGE_RUST_CACHE}else{"$env:LOCALAPPDATA\QigeBuildCache\rust-1.85.1"}
$llvm=if($env:QIGE_GENIE_CACHE){$env:QIGE_GENIE_CACHE}else{"$env:LOCALAPPDATA\QigeBuildCache\genie"}
$rc="$rust\bin\rustc.exe"
$cc="$llvm\llvm-mingw-20261215-ucrt-x86_64\bin\x86_64-w64-mingw32"
if(!(Test-Path $rc)){$rc='rustc.exe'}
if(!(Test-Path "$cc-clang.exe")){$cc='x86_64-w64-mingw32'}
$driver=@'
#![allow(dead_code,clashing_extern_declarations)]
mod data;
mod panel;
mod profile;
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
        pub fn GetModuleHandleW(name:*const u16)->H;
        pub fn CloseHandle(h:H)->i32;
    }
    pub fn tip(_:H,msg:&str){let _=std::fs::write("failure",msg);}
}
use win::*;
#[repr(C)]
struct Startup {
    cb:u32,reserved:H,desktop:*const u16,title:H,params:[u32;8],
    show:u16,cb_reserved:u16,reserved2:H,stdio:[H;3],
}
#[repr(C)]
struct Child {process:H,thread:H,pid:u32,tid:u32}
extern "system" {
    fn SetErrorMode(flags:u32)->u32;
    fn CreateDesktopW(name:*const u16,device:H,mode:H,flags:u32,access:u32,attrs:H)->H;
    fn CloseDesktop(desk:H)->i32;
    fn OpenDesktopW(name:*const u16,flags:u32,inherit:i32,access:u32)->H;
    fn GetCurrentThreadId()->u32;
    fn GetThreadDesktop(tid:u32)->H;
    fn GetUserObjectInformationW(h:H,index:i32,info:*mut u16,len:u32,needed:*mut u32)->i32;
    fn CreateProcessW(file:*const u16,cmd:*mut u16,proc:H,thread:H,inherit:i32,flags:u32,env:H,
        cwd:H,info:*mut Startup,child:*mut Child)->i32;
    fn GetExitCodeProcess(p:H,status:*mut u32)->i32;
}
// The windowless bootstrap holds the private desktop until the worker and
// restarted fixture finish. No switching, foreground activation or input.
unsafe fn isolate(target:&std::path::Path,desk:&[u16])->i32 {
    let desktop=CreateDesktopW(desk.as_ptr(),0,0,0,0x000f01ff,0);
    if desktop==0{return 20;}
    let mut start:Startup=std::mem::zeroed();
    start.cb=std::mem::size_of::<Startup>() as u32;
    start.desktop=desk.as_ptr();
    let mut child:Child=std::mem::zeroed();
    let name=target.to_str().unwrap();
    let mut cmd=wide(&format!("\"{name}\" --fixture"));
    let result=if CreateProcessW(wide(name).as_ptr(),cmd.as_mut_ptr(),0,0,0,0x08000000,0,0,&mut start,&mut child)!=0 {
        CloseHandle(child.thread);
        let mut status=0;
        let ok=WaitForSingleObject(child.process,20000)==0 &&
            GetExitCodeProcess(child.process,&mut status)!=0 && status==0;
        CloseHandle(child.process);
        if ok {
            for _ in 0..180{
                if std::path::Path::new("updated").exists() || std::path::Path::new("failure").exists(){break}
                std::thread::sleep(std::time::Duration::from_millis(100));
            }
            if std::path::Path::new("updated").exists(){0}else{23}
        }else{22}
    }else{21};
    CloseDesktop(desktop);
    result
}
unsafe fn isolated(desk:&[u16])->bool {
    let mut name=[0u16;128];
    let mut bytes=0;
    let current=GetThreadDesktop(GetCurrentThreadId());
    // A descendant may proceed only on this exact private desktop.
    // Keep an inheritable desktop handle for Command::spawn's next process.
    current!=0 && GetUserObjectInformationW(current,2,name.as_mut_ptr(),256,&mut bytes)!=0
        && bytes as usize==desk.len()*2 && name.get(..desk.len())==Some(desk)
        && OpenDesktopW(desk.as_ptr(),0,1,0x01ff)!=0
}
#[no_mangle]
pub extern "C" fn main()->i32{
    unsafe{SetErrorMode(0x8003);}
    let dir=std::env::current_dir().unwrap();
    if !dir.file_name().unwrap().to_string_lossy().starts_with("upgrade-check-")
        || std::env::var_os("LOCALAPPDATA").as_deref()!=Some(dir.as_os_str())
        || dir.parent().unwrap().file_name().unwrap()!="verify" { return 2; }
    let exe=std::env::current_exe().unwrap();
    let target=dir.join("Qige.exe");
    let cache=dir.join("QigeLauncher").join("updates");
    let a:Vec<_>=std::env::args().collect();
    let desk=wide(&format!("Qige-{}",dir.file_name().unwrap().to_string_lossy()));
    if exe==dir.join("isolate.exe") && a.len()==2 && a[1]=="--isolate"{
        return unsafe{isolate(&target,&desk)};
    }
    if !unsafe{isolated(&desk)} {win::tip(0,"Private desktop verification failed");return 19;}
    if exe!=target && exe.parent()!=Some(cache.as_path()) {return 3;}
    match a.get(1).map(String::as_str){
        Some("--fixture") if exe==target => {
            let Ok(hash)=std::fs::read_to_string("expected") else{return 4};
            if hash.len()!=64 || !hash.bytes().all(|c|c.is_ascii_hexdigit()){return 5;}
            let stage=cache.join(format!("{hash}.exe"));
            match update::fixture(&stage, hash){
                Ok(())=>0,Err(e)=>{win::tip(0,e);6}
            }
        }
        Some("--install-native") if exe.parent()==Some(cache.as_path()) => update::installer().unwrap_or(7),
        Some("--updated-native") if exe==target => {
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
$target=Join-Path $work 'Qige.exe'
$next=Join-Path $work 'new.exe'
$runner=Join-Path $work 'isolate.exe'
$preview=Join-Path $work 'Qige-Rust.exe'
[IO.File]::WriteAllText($preview,'preview-stays')
[IO.File]::WriteAllText("$work\driver.rs",$driver)
[IO.File]::WriteAllText("$work\update.rs",[IO.File]::ReadAllText("$root\src\native\update.rs")+$entry)
Copy-Item -LiteralPath "$root\src\upgrade.rs" -Destination "$work\upgrade.rs"
Copy-Item -LiteralPath "$root\src\profile.rs" -Destination "$work\profile.rs"
Copy-Item -LiteralPath "$root\src\panel.rs" -Destination "$work\panel.rs"
Copy-Item -LiteralPath "$root\src\native\data.rs" -Destination "$work\data.rs"
Copy-Item -LiteralPath "$root\src\native\gitee_download.rs" -Destination "$work\gitee_download.rs"
Copy-Item -LiteralPath "$root\src\native\legacy_install.rs" -Destination "$work\legacy_install.rs"
Copy-Item -LiteralPath "$root\src\native\version.rs" -Destination "$work\version.rs"
$resource=[IO.File]::ReadAllText("$root\src\native\app.rc") -replace '(?m)^\d+ (?:ICON|24) .*$', ''
& $rc "$work\driver.rs" --crate-name fixture --edition=2021 --target x86_64-pc-windows-gnu --crate-type=staticlib -C opt-level=1 -C panic=abort -o "$work\test.a"
if($LASTEXITCODE){throw 'Failed to compile updater fixture'}
foreach($name in $target,$next){
    $version=if($name -eq $target){'0.0.1'}else{'0.0.2'}
    [IO.File]::WriteAllText("$work\test.rc",$resource)
    & "$cc-windres.exe" --codepage=65001 "-DQIGE_TUPLE=$($version.Replace('.',','))" "-DQIGE_VERSION=$version" "-DQIGE_FILEVERSION=$version.0" -i "$work\test.rc" -O coff -o "$work\test.res"
    if($LASTEXITCODE){throw 'Failed to compile fixture metadata'}
    & "$cc-clang.exe" -mwindows -static '-Wl,--no-insert-timestamp,--gc-sections' -s "$work\test.res" "$work\test.a" -ladvapi32 -lbcrypt -lntdll -luserenv -lws2_32 -ldbghelp -lunwind -lwinhttp -lversion -luser32 -o $name
    if($LASTEXITCODE){throw 'Failed to link updater fixture'}
}
if((Get-Item $target).VersionInfo.ProductVersion -ne '0.0.1' -or (Get-Item $next).VersionInfo.ProductVersion -ne '0.0.2'){throw 'Fixture identity mismatch'}
if($CompileOnly) { "PASS native handoff fixture compilation" } else {
Copy-Item -LiteralPath $target -Destination $runner
$hash=(Get-FileHash -LiteralPath $next).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$work\expected",$hash)
Move-Item -LiteralPath $next -Destination "$cache\$hash.exe"
$si=[Diagnostics.ProcessStartInfo]::new($runner,'--isolate')
$si.UseShellExecute=$false
$si.WindowStyle='Hidden'
$si.CreateNoWindow=$true
$si.WorkingDirectory=$work
$si.EnvironmentVariables['LOCALAPPDATA']=$work
$job=[Diagnostics.Process]::Start($si)
if(!$job.WaitForExit(42000)){throw "Fixture timed out, check $work"}
if(Test-Path "$work\failure"){throw [IO.File]::ReadAllText("$work\failure")}
if($job.ExitCode -ne 0){throw "Fixture failed with $($job.ExitCode), check $work"}
if([IO.File]::ReadAllText("$work\updated") -ne $hash -or (Get-FileHash -LiteralPath $target).Hash -ine $hash -or
    [IO.File]::ReadAllText($preview) -ne 'preview-stays' -or (Get-ChildItem $cache -File) -or
    (Get-ChildItem $work -Filter '*.new') -or (Get-Item $target).VersionInfo.ProductVersion -ne '0.0.2'){throw 'Wrong install destination, digest or leftover package'}
"PASS private-desktop native install handoff, restart, digest, cache removal and preview sentinel"
}
$base=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'verify')).Path
$full=(Resolve-Path -LiteralPath $work).Path
if((Split-Path $full -Parent) -eq $base -and (Split-Path $full -Leaf) -cmatch '^upgrade-check-[a-f0-9]{32}$'){
    Start-Sleep -Milliseconds 300
    Remove-Item -LiteralPath $full -Recurse -Force
}
