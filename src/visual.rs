//! Shared pixel passes for WPF BGRA icons and premultiplied Dock reflections.
use core::slice;

#[repr(C)]
pub struct Bounds { left:i32, top:i32, width:i32, height:i32 }

#[no_mangle]
pub unsafe extern "system" fn qige_icon(pixels:*const u8,len:i32,w:i32,h:i32,bounds:&mut Bounds)->i32 {
    if w<=0 || h<=0 || pixels.is_null() || w as i64*h as i64>len as i64/4 { return -1; }
    let raw=slice::from_raw_parts(pixels,w as usize*h as usize*4);
    let (mut left,mut top,mut right,mut bottom)=(w,h,-1,-1);
    let (mut visible,mut contrast)=(0u64,0u64);
    for (y,row) in raw.chunks_exact(w as usize*4).enumerate() {
        for (x,p) in row.chunks_exact(4).enumerate() {
            let a=p[3] as u32;
            if a<16 {continue;}
            left=left.min(x as i32); top=top.min(y as i32);
            right=right.max(x as i32); bottom=y as i32;
            visible+=a as u64;
            let luma=(54*p[2] as u32+183*p[1] as u32+19*p[0] as u32)>>8;
            if (255-luma)*a>=48*255 { contrast+=a as u64; }
        }
    }
    if visible==0 { *bounds=Bounds{left:0,top:0,width:0,height:0}; return 0; }
    *bounds=Bounds{left,top,width:right-left+1,height:bottom-top+1};
    if contrast*20<visible {2} else {1}
}

#[repr(C)]
pub struct Sample {
    pub output:u32, pub backdrop:u32, pub before:u32, pub after:u32, pub near:u32, pub far:u32,
    pub light:u8, pub reflection:u8, pub alpha:u8, pub pad:u8,
}

#[no_mangle]
pub unsafe extern "system" fn qige_paint(samples:*const Sample,count:i32,screen:*const u8,src_len:i32,
    output:*mut u8,dst_len:i32,refract:i32)->i32 {
    if count<0 || samples.is_null() || screen.is_null() || src_len<4 || output.is_null() || dst_len<4 {return -1;}
    // A resize can request an unlit frame while the worker is capturing.
    let src=if refract==0 { &[][..] } else {slice::from_raw_parts(screen,src_len as usize)};
    let dst=slice::from_raw_parts_mut(output,dst_len as usize);
    let mut changed=false;
    for sample in slice::from_raw_parts(samples,count as usize) {
        let at=sample.output as usize;
        if at+4>dst.len() { return -1; }
        let alpha=if refract!=0 {sample.alpha} else {sample.light};
        let indices=[sample.backdrop,sample.before,sample.after,sample.near,sample.far];
        if refract!=0 && indices.iter().any(|&i| i as usize+3>src.len()) { return -1; }
        for c in 0..3 {
            let mut color=sample.light as u32*(255-7*c as u32)/255;
            if refract!=0 {
                let pixel=|i:u32| src[i as usize+c] as u32;
                let value=(2*pixel(sample.backdrop)+pixel(sample.before)+pixel(sample.after)
                    +pixel(sample.near)+pixel(sample.far)+3)/6;
                color+=value*sample.reflection as u32/255;
            }
            let next=color.min(alpha as u32) as u8;
            changed|=dst[at+c]!=next;
            dst[at+c]=next;
        }
        changed|=dst[at+3]!=alpha;
        dst[at+3]=alpha;
    }
    changed as i32
}

#[no_mangle]
pub unsafe extern "system" fn qige_ink(pixels:*const u32,count:i32,width:i32,x0:i32,y0:i32,x1:i32,y1:i32,
    linear:*const [f64;256])->i32 {
    if count<0 || width<=0 || x0<0 || y0<0 || x1<=x0 || y1<=y0 || x1>width || y1>count/width ||
        linear.is_null() || pixels.is_null() { return -1; }
    let pixels=slice::from_raw_parts(pixels,count as usize);
    let linear=&*linear;
    let mut light=0.0;
    for y in y0..y1 {
        for x in x0..x1 {
            let p=pixels[(y*width+x) as usize];
            let grey=(255-(p>>24))/2;
            let value=|i:u32| linear[(((p>>i)&255)+grey).min(255) as usize];
            light+=0.2126*value(16)+0.7152*value(8)+0.0722*value(0);
        }
    }
    (light<0.17913*((x1-x0)*(y1-y0)) as f64) as i32
}
