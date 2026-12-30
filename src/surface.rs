//! Windows window materials and a top-down 32-bit Dock lens.
//! The UI owns the DIB. Only one capture can be in flight, and a pending
//! DIB is released after that capture returns, even if the window closed.
use crate::visual::Sample;
use core::ptr;

type H=usize;

extern "system" {
    fn DwmSetWindowAttribute(hwnd:H, attr:u32, value:&i32, bytes:u32)->i32;
    fn DwmExtendFrameIntoClientArea(hwnd:H, margins:&[i32;4])->i32;
    fn GetDC(window:H)->H;
    fn ReleaseDC(window:H,dc:H)->i32;
    fn CreateCompatibleDC(dc:H)->H;
    fn CreateDIBSection(dc:H,header:&[i32;10],usage:u32,bits:&mut *mut u8,section:H,offset:u32)->H;
    fn DeleteDC(dc:H)->i32;
    fn DeleteObject(obj:H)->i32;
    fn SelectObject(dc:H,obj:H)->H;
    fn BitBlt(dst:H,x:i32,y:i32,w:i32,h:i32,src:H,left:i32,top:i32,op:u32)->i32;
    fn GdiFlush()->i32;
}
extern "C" {
    fn exp(x:f64)->f64;
    fn sqrt(x:f64)->f64;
    fn nearbyint(x:f64)->f64;
}

#[no_mangle]
pub unsafe extern "system" fn qige_material(hwnd:H,dark:i32,acrylic:i32)->i32 {
    if hwnd==0 {return 0;}
    if DwmSetWindowAttribute(hwnd,20,&dark,4)!=0 { DwmSetWindowAttribute(hwnd,19,&dark,4); }
    (acrylic!=0 && DwmSetWindowAttribute(hwnd,38,&3,4)==0 &&
        DwmExtendFrameIntoClientArea(hwnd,&[-1;4])==0) as i32
}

#[repr(C)]
pub struct Dib {
    dc:H, bitmap:H, previous:H, bits:*mut u8, width:i32, height:i32,
}

struct Screen(H);
impl Drop for Screen {
    fn drop(&mut self) {
        if self.0!=0 {unsafe{ReleaseDC(0,self.0);}}
    }
}

#[no_mangle]
pub unsafe extern "system" fn qige_dib_create(d:&mut Dib,width:i32,height:i32)->i32 {
    if d.dc!=0 || width<=0 || height<=0 || width as i64*height as i64>i32::MAX as i64/4 {return 0;}
    let screen=Screen(GetDC(0));
    if screen.0==0 {return 0;}
    let dc=CreateCompatibleDC(screen.0);
    if dc==0 {return 0;}
    let mut bits=ptr::null_mut();
    // BITMAPINFOHEADER: negative height preserves the top-to-bottom WPF row order.
    let header=[40,width,-height,1|(32<<16),0,0,0,0,0,0];
    let bitmap=CreateDIBSection(screen.0,&header,0,&mut bits,0,0);
    let previous=if bitmap!=0 && !bits.is_null() {SelectObject(dc,bitmap)} else {0};
    if previous==0 || previous==H::MAX {
        if bitmap!=0 {DeleteObject(bitmap);}
        DeleteDC(dc);
        return 0;
    }
    *d=Dib{dc,bitmap,previous,bits,width,height};
    1
}

#[no_mangle]
pub unsafe extern "system" fn qige_dib_release(d:&mut Dib) {
    if d.dc!=0 {
        SelectObject(d.dc,d.previous);
        DeleteObject(d.bitmap);
        DeleteDC(d.dc);
        *d=core::mem::zeroed();
    }
}

#[repr(C)]
pub struct Clip {left:i32, top:i32, right:i32, bottom:i32}

// Never read the interior, another monitor or pixels under the Dock itself.
#[no_mangle]
pub unsafe extern "system" fn qige_dib_read(d:&Dib,m:&Clip,x:i32,y:i32,p:i32)->i32 {
    let (w,h)=(d.width,d.height);
    if d.dc==0 || p<=0 || p>w/2 || p>h/2 {return 0;}
    let screen=Screen(GetDC(0));
    if screen.0==0 {return 0;}
    let mut ok=true;
    for (l,t,r,b) in [(0,0,w,p),(0,p,p,h-p),(w-p,p,w,h-p),(0,h-p,w,h)] {
        let a=l.max(m.left.saturating_sub(x));
        let c=r.min(m.right.saturating_sub(x));
        let u=t.max(m.top.saturating_sub(y));
        let v=b.min(m.bottom.saturating_sub(y));
        // Clear clipped strips only. A fully covered strip is overwritten below.
        if (l,t,r,b)!=(a,u,c,v) {
            for row in t..b {
                ptr::write_bytes(d.bits.add(((row*w+l)*4) as usize),0,((r-l)*4) as usize);
            }
        }
        if c>a && v>u {
            ok &= BitBlt(d.dc,a,u,c-a,v-u,screen.0,x+a,y+u,0x00cc0020)!=0;
        }
    }
    (GdiFlush()!=0 && ok) as i32
}

fn ray(position:f64,normal:f64,extent:f64)->f64 {
    if normal>0. {(extent-position)/normal}
    else if normal<0. {-position/normal} else {f64::INFINITY}
}
fn index(pixel:f64,extent:i32)->i32 { (pixel as i32).clamp(0,extent-1) }

// Count once, then populate the exact number of samples without a growing list.
// Only points within the bevel can contribute. Skip the entire flat interior.
#[no_mangle]
pub unsafe extern "system" fn qige_lens(w:i32,h:i32,radius:i32,p:i32,scale:f64,out:*mut Sample,capacity:i32)->i32 {
    if w<=0 || h<=0 || radius<0 || p<0 || !(0.1..=16.).contains(&scale) || capacity<0 ||
        w>65536 || h>65536 || p>1024 || (w+2*p) as i64*(h+2*p) as i64>i32::MAX as i64/4 {return -1;}
    let (width,height)=(w as f64,h as f64);
    let corner=(radius as f64).min(width.min(height)/2.);
    let (sw,sh)=(w+2*p,h+2*p);
    let pixel=|x,y| ((index(y,sh)*sw+index(x,sw))*4) as u32;
    let mut count=0;
    for y in 0..h {
        let py=y as f64+0.5;
        let dy=py-py.clamp(corner,height-corner);
        let mut x=0;
        while x<w {
            let px=x as f64+0.5;
            if px>=corner && px<width-corner && corner-dy.abs()>=3.8*scale {
                x=(width-corner) as i32;
                continue;
            }
            let dx=px-px.clamp(corner,width-corner);
            let at=(y*w+x)*4;
            x+=1;
            let length=sqrt(dx*dx+dy*dy);
            if length==0. {continue;}
            let depth=corner-length;
            let coverage=(depth+0.5).min(1.);
            if coverage<=0. {continue;}
            let (nx,ny)=(dx/length,dy/length);
            let cap=nx.abs();
            let inset=(depth/scale).max(0.);
            let bevel=3.8+3.*cap;
            if inset>=bevel {continue;}
            count+=1;
            if out.is_null() {continue;}
            if count>capacity {return -1;}
            let distance=ray(px,nx,width).min(ray(py,ny,height))+(3.5+5.5*inset/bevel)*scale;
            let sx=index(p as f64+px+distance*nx,sw) as f64;
            let sy=index(p as f64+py+distance*ny,sh) as f64;
            let a=(inset-0.65)/0.72;
            let b=(inset-1.5)/1.4;
            let direction=0.68+0.32*(0.78*nx+0.63*ny).abs();
            let light=((0.12+0.78*cap*cap)*exp(-a*a)*direction+(0.025+0.15*cap)*exp(-b*b)).min(1.);
            let reflected=(0.18+0.48*cap)*(1.-inset/bevel)*(inset/0.85).min(1.)*coverage*(1.-light);
            let (t,n)=(4.*scale,2.*scale);
            out.add((count-1) as usize).write(Sample{
                output:at as u32,backdrop:pixel(sx,sy),
                before:pixel(sx-t*ny,sy+t*nx),after:pixel(sx+t*ny,sy-t*nx),
                near:pixel(sx-n*nx,sy-n*ny),far:pixel(sx+n*nx,sy+n*ny),
                light:nearbyint(light*coverage*255.) as u8,
                reflection:nearbyint(reflected*255.) as u8,
                alpha:nearbyint((light*coverage+reflected)*255.) as u8,pad:0,
            });
        }
    }
    count
}
