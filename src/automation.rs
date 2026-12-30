//! Small OLE automation adapter for Explorer and the user's login task.
//! The calling thread owns its COM apartment. Every returned object / BSTR
//! has one owner, including when enumeration is cancelled or a call fails.
use core::{ffi::c_void,mem,ptr,slice};
use crate::shortcut::Guid;
type Obj=*mut c_void;
type Result<T>=core::result::Result<T,i32>;
const NO_IID:Guid=Guid(0,0,0,[0;8]);
const DISPATCH:Guid=Guid(0x20400,0,0,[0xc0,0,0,0,0,0,0,0x46]);
const SHELL:Guid=Guid(0x13709620,0xc279,0x11ce,[0xa4,0x9e,0x44,0x45,0x53,0x54,0,0]);
const WINDOWS:Guid=Guid(0x9ba05972,0xf6a8,0x11cf,[0xa4,0x42,0,0xa0,0xc9,0x0a,0x8f,0x39]);
const SHELL_WINDOWS:Guid=Guid(0x85cb6900,0x4d95,0x11cf,[0x96,0x0c,0,0x80,0xc7,0xf4,0xee,0x85]);
const SCHEDULER:Guid=Guid(0x0f87369f,0xa4e5,0x4cfc,[0xbd,0x3e,0x73,0xe6,0x15,0x45,0x72,0xdd]);
const INVALID:i32=0x80070057u32 as i32;
const MISSING:i32=0x80070002u32 as i32;
const NO_OBJECT:i32=0x80004003u32 as i32;
#[repr(C)]
struct Value {kind:u16,padding:[u16;3],data:usize,extra:usize}
#[repr(C)]
struct Params {args:*mut Value,names:*mut i32,count:u32,named:u32}
#[repr(C)]
struct Exception {code:u16,reserved:u16,source:*mut u16,description:*mut u16,help:*mut u16,
    context:u32,unused:Obj,fill:Obj,status:i32}
extern "system" {
    fn CoInitializeEx(reserved:Obj,mode:u32)->i32;
    fn CoUninitialize();
    fn CoCreateInstance(clsid:&Guid,outer:Obj,context:u32,iid:&Guid,object:&mut Obj)->i32;
    fn VariantClear(value:&mut Value)->i32;
    fn SysAllocString(s:*const u16)->*mut u16;
    fn SysAllocStringLen(s:*const u16,len:u32)->*mut u16;
    fn SysStringLen(s:*const u16)->u32;
    fn SysFreeString(s:*mut u16);
    fn CompareStringOrdinal(a:*const u16,n:i32,b:*const u16,m:i32,ignore_case:i32)->i32;
}
// The calling thread may already be an STA, or a fresh discovery worker.
// Only balance our own successful CoInitializeEx, including S_FALSE.
struct Apartment(bool);
impl Apartment {
    unsafe fn enter()->Self { Self(CoInitializeEx(ptr::null_mut(),0)>=0) }
}
impl Drop for Apartment {
    fn drop(&mut self) {if self.0 {unsafe {CoUninitialize();}}}
}
impl Drop for Value {
    fn drop(&mut self) {if self.kind!=0 {unsafe {VariantClear(self);}}}
}
impl Value {
    fn new(kind:u16,data:usize)->Self {Self{kind,data,padding:[0;3],extra:0}}
    fn empty()->Self {Self::new(0,0)}
    fn int(n:i32)->Self {Self::new(3,n as u32 as usize)}
    fn boolean(value:bool)->Self {Self::new(11,if value {65535} else {0})}
    unsafe fn string(s:*const u16)->Result<Self> {
        if s.is_null(){return Err(INVALID);}
        Self::owned_string(SysAllocString(s))
    }
    fn text(s:&str)->Result<Self> {
        let mut data=[0u16;128];
        let mut n=0;
        for c in s.encode_utf16() {
            if n==data.len(){return Err(INVALID);}
            data[n]=c;n+=1;
        }
        unsafe {Self::owned_string(SysAllocStringLen(data.as_ptr(),n as u32))}
    }
    fn owned_string(p:*mut u16)->Result<Self> {
        if p.is_null(){Err(0x8007000eu32 as i32)}else{Ok(Self::new(8,p as usize))}
    }
    fn number(&self)->Result<i32> {
        match self.kind {2=>Ok(self.data as i16 as i32),3|19|22|23=>Ok(self.data as i32),
            11=>Ok((self.data as u16!=0) as i32),_=>Err(INVALID)}
    }
    fn string_data(&self)->Result<&[u16]> {
        if self.kind!=8 {return Err(INVALID);}
        if self.data==0 {return Ok(&[]);}
        let p=self.data as *const u16;
        unsafe {Ok(slice::from_raw_parts(p,SysStringLen(p) as usize))}
    }
    fn equals(&self,literal:&str)->bool {
        self.string_data().is_ok_and(|s|s.iter().copied().eq(literal.encode_utf16()))
    }
    unsafe fn equal_path(&self,path:*const u16)->bool {
        self.kind==8 && self.data!=0 && !path.is_null() &&
            CompareStringOrdinal(self.data as *const u16,-1,path,-1,1)==2
    }
    unsafe fn create(class:&Guid,iid:&Guid)->Result<Self> {
        let mut object=ptr::null_mut();
        let hr=CoCreateInstance(class,ptr::null_mut(),5,iid,&mut object);
        if hr<0 {Err(hr)}else{Ok(Self::new(9,object as usize))}
    }
    fn object(&self)->Result<Obj> {
        if self.kind!=9 || self.data==0 {Err(NO_OBJECT)}else{Ok(self.data as Obj)}
    }
    unsafe fn slot(&self,index:usize)->Result<Obj> {
        Ok(*(*(self.object()? as *const *const Obj)).add(index))
    }
    unsafe fn invoke(&self,name:&str,flags:u16,args:&mut [Self])->Result<Self> {
        let mut wide=[0u16;64];
        if name.len()>=wide.len(){return Err(INVALID);}
        for (out,c) in wide.iter_mut().zip(name.encode_utf16()){*out=c;}
        let lookup:unsafe extern "system" fn(Obj,&Guid,*const *const u16,u32,u32,&mut i32)->i32=mem::transmute(self.slot(5)?);
        let mut id=0;
        let status=lookup(self.object()?,&NO_IID,&wide.as_ptr(),1,0x400,&mut id);
        if status<0 {return Err(status);}
        let call:unsafe extern "system" fn(Obj,i32,&Guid,u32,u16,&mut Params,&mut Value,&mut Exception,&mut u32)->i32=mem::transmute(self.slot(6)?);
        args.reverse();
        let mut property=-3;
        let mut params=Params{args:args.as_mut_ptr(),names:&mut property,count:args.len() as u32,named:(flags==4) as u32};
        let mut output=Self::empty();
        let mut error:Exception=mem::zeroed();
        let hr=call(self.object()?,id,&NO_IID,0x400,flags,&mut params,&mut output,&mut error,&mut 0);
        for p in [error.source,error.description,error.help] {SysFreeString(p);}
        if hr<0 {Err(if error.status<0 {error.status} else {hr})}else{Ok(output)}
    }
    unsafe fn prop(&self,n:&str)->Result<Self> {self.invoke(n,2,&mut [])}
    unsafe fn get(&self,n:&str)->Result<i32>{self.prop(n)?.number()}
    unsafe fn set(&self,n:&str,value:Self)->Result<()>{self.invoke(n,4,&mut [value]).map(drop)}
    unsafe fn call(&self,n:&str,a:&mut [Self])->Result<Self>{self.invoke(n,1,a)}
}

// Use the desktop's existing automation object, including when all file
// browser windows are closed. New apps must be launched by Explorer.
unsafe fn desktop()->Result<Value> {
    let windows=Value::create(&WINDOWS,&SHELL_WINDOWS)?;
    let find:unsafe extern "system" fn(Obj,&mut Value,&mut Value,i32,&mut i32,i32,&mut Obj)->i32=mem::transmute(windows.slot(15)?);
    let mut browser=ptr::null_mut();
    let status=find(windows.object()?,&mut Value::int(0),&mut Value::empty(),8,&mut 0,1,&mut browser);
    if status<0 {return Err(status);}
    Value::new(9,browser as usize).prop("Document")?.prop("Application")
}

unsafe fn launch(command:i32,path:*const u16,args:*const u16,dir:*const u16,show:i32)->Result<i32>{
    let shell=desktop()?;
    match command {
        0=>{shell.call("ShellExecute",&mut [Value::string(path)?,Value::string(args)?,Value::string(dir)?,Value::text("")?,Value::int(show)])?;}
        1=>{shell.call("FileRun",&mut [])?;}
        2=>{shell.call("ToggleDesktop",&mut [])?;}
        3=>{
            let apps=shell.call("NameSpace",&mut [Value::text("shell:AppsFolder")?])?;
            if apps.object().is_err(){return Ok(0);}
            let app=apps.call("ParseName",&mut [Value::string(path)?])?;
            if app.object().is_err(){return Ok(0);}
            app.call("InvokeVerb",&mut [Value::text("open")?])?;
        }
        _=>return Err(INVALID)
    }
    Ok(1)
}
#[no_mangle]
pub unsafe extern "system" fn qige_explorer(command:i32,path:*const u16,args:*const u16,dir:*const u16,show:i32)->i32 {
    let _com=Apartment::enter();
    launch(command,path,args,dir,show).unwrap_or_else(|e|e)
}

type Add=extern "system" fn(*const u16,i32,*const u16,i32)->i32;
unsafe fn applications(add:Add)->Result<i32> {
    let shell=Value::create(&SHELL,&DISPATCH)?;
    let apps=shell.call("NameSpace",&mut [Value::text("shell:AppsFolder")?])?;
    if apps.object().is_err(){return Ok(0);}
    let items=apps.call("Items",&mut [])?;
    let count=items.get("Count")?;
    for i in 0..count {
        let item=items.call("Item",&mut [Value::int(i)])?;
        let name=item.prop("Name")?;
        let path=item.prop("Path")?;
        let n=name.string_data()?;
        let p=path.string_data()?;
        if p.contains(&33) && !p.iter().any(|c|matches!(c,0|34|47|92)) && !n.is_empty()
            && add(n.as_ptr(),n.len() as i32,p.as_ptr(),p.len() as i32)==0 {break;}
    }
    Ok(count)
}
#[no_mangle]
pub unsafe extern "system" fn qige_registered_apps(add:Add)->i32 {
    let _com=Apartment::enter();
    applications(add).unwrap_or_else(|e|e)
}

struct Login {
    sid:*const u16, path:*const u16, directory:*const u16, arguments:*const u16,
}
impl Login {
    unsafe fn definition(&self,service:&Value)->Result<Value> {
        let task=service.call("NewTask",&mut [Value::int(0)])?;
        let info=task.prop("RegistrationInfo")?;
        info.set("Source",Value::text("Qige.Launcher")?)?;
        info.set("Description",Value::text("登录后立即在后台启动启格并注册呼出快捷键。")?)?;
        let principal=task.prop("Principal")?;
        principal.set("UserId",Value::string(self.sid)?)?;
        principal.set("LogonType",Value::int(3))?;
        principal.set("RunLevel",Value::int(0))?;
        let trigger=task.prop("Triggers")?.call("Create",&mut [Value::int(9)])?;
        trigger.set("UserId",Value::string(self.sid)?)?;
        trigger.set("Delay",Value::text("PT0S")?)?;
        let options=task.prop("Settings")?;
        options.set("DisallowStartIfOnBatteries",Value::boolean(false))?;
        options.set("StopIfGoingOnBatteries",Value::boolean(false))?;
        options.set("ExecutionTimeLimit",Value::text("PT0S")?)?;
        options.set("MultipleInstances",Value::int(2))?;
        options.set("Priority",Value::int(5))?;
        options.set("RestartInterval",Value::text("PT1M")?)?;
        options.set("RestartCount",Value::int(2))?;
        let action=task.prop("Actions")?.call("Create",&mut [Value::int(0)])?;
        action.set("Path",Value::string(self.path)?)?;
        action.set("WorkingDirectory",Value::string(self.directory)?)?;
        action.set("Arguments",Value::string(self.arguments)?)?;
        Ok(task)
    }
    unsafe fn matches(&self,task:&Value)->Result<bool> {
        let actions=task.prop("Actions")?;
        let triggers=task.prop("Triggers")?;
        if actions.get("Count")?!=1 || triggers.get("Count")?!=1 {return Ok(false);}
        let a=actions.invoke("Item",2,&mut [Value::int(1)])?;
        let t=triggers.invoke("Item",2,&mut [Value::int(1)])?;
        let options=task.prop("Settings")?;
        Ok(a.get("Type")?==0 && t.get("Type")?==9 && t.get("Enabled")?!=0 &&
            a.prop("Path")?.equal_path(self.path) && a.prop("WorkingDirectory")?.equal_path(self.directory) &&
            a.prop("Arguments")?.string_data()?==Value::string(self.arguments)?.string_data()? &&
            options.get("RunOnlyIfIdle")?==0 && options.get("RunOnlyIfNetworkAvailable")?==0 &&
            options.get("DisallowStartIfOnBatteries")?==0 && options.get("StopIfGoingOnBatteries")?==0 &&
            options.prop("ExecutionTimeLimit")?.equals("PT0S") && options.get("RestartCount")?==2 &&
            options.prop("RestartInterval")?.equals("PT1M"))
    }
    unsafe fn process(&self,op:i32,name:*const u16)->Result<i32> {
        let service=Value::create(&SCHEDULER,&DISPATCH)?;
        service.call("Connect",&mut [Value::empty(),Value::empty(),Value::empty(),Value::empty()])?;
        if op==4 {
            // Exercise serialization on an unregistered definition. No task
            // folder is opened and no login setting is modified in this mode.
            let task=self.definition(&service)?;
            return Ok(self.matches(&task)? as i32);
        }
        let folder=service.call("GetFolder",&mut [Value::text("\\")?])?;
        let mut exists=false;
        let mut enabled=false;
        match folder.call("GetTask",&mut [Value::string(name)?]) {
            Ok(task)=>{
                let def=task.prop("Definition")?;
                if !def.prop("RegistrationInfo")?.prop("Source")?.equals("Qige.Launcher"){
                    return if op==0 || op==3 {Ok(0)} else {Err(0x800700b7u32 as i32)};
                }
                exists=true;
                enabled=task.get("Enabled")?!=0;
                if op==3 && enabled && self.matches(&def)? {return Ok(0);}
            }
            Err(MISSING)=>{}
            Err(error)=>return Err(error),
        }
        match op {
            0=>return Ok(enabled as i32),
            1=>{
                if exists {folder.call("DeleteTask",&mut [Value::string(name)?,Value::int(0)])?;}
                return Ok(0);
            }
            2=>{}
            3 if !enabled=>return Ok(0),
            3=>{}
            _=>return Err(INVALID),
        }
        // Repair is update-only; never recreate an entry the user disabled.
        folder.call("RegisterTaskDefinition",&mut [Value::string(name)?,self.definition(&service)?,
            Value::int(if op==3 {4} else {6}),Value::string(self.sid)?,Value::empty(),Value::int(3),Value::empty()])?;
        Ok(1)
    }
}

#[no_mangle]
pub unsafe extern "system" fn qige_login_task(op:i32,name:*const u16,sid:*const u16,path:*const u16,
        directory:*const u16,arguments:*const u16)->i32 {
    let _com=Apartment::enter();
    Login{sid,path,directory,arguments}.process(op,name).unwrap_or_else(|e|e)
}
