//! Vector paths in device-independent coordinates. Keep arcs as arcs rather
//! than rasterizing a bitmap at one scale. The host plays back one path at a time.
#[derive(Copy,Clone,Default)]
#[repr(C)]
pub struct Segment {
    pub(crate) x:f64, pub(crate) y:f64, pub(crate) a:f64, pub(crate) b:f64,
    pub(crate) c:f64, pub(crate) d:f64, pub(crate) verb:i32, pad:i32
}

fn line(x:f64,y:f64)->Segment {
    Segment{x,y,..Segment::default()}
}
fn arc(x:f64,y:f64,r:f64,clockwise:bool)->Segment {
    Segment{x,y,a:r,verb:if clockwise {1} else {-1},..Segment::default()}
}
fn curve(a:f64,b:f64,c:f64,d:f64,x:f64,y:f64)->Segment {
    Segment{x,y,a,b,c,d,verb:2,pad:0}
}

#[no_mangle]
pub unsafe extern "system" fn qige_outline(island:i32,w:f64,h:f64,radius:f64,
    inset:f64,lift:f64,shoulder:f64,segments:*mut Segment,capacity:i32)->i32 {
    if segments.is_null() || capacity<9 || w<=0. || h<=0. || radius<=0. {return 0;}
    let path=core::slice::from_raw_parts_mut(segments,9);
    if island!=0 {
        let r=radius-inset;
        let side=shoulder+inset;
        let bottom=h-inset;
        path.copy_from_slice(&[
            line(0.,-inset),line(w,-inset),arc(w-side,shoulder,side,false),
            line(w-side,bottom-r),arc(w-side-r,bottom,r,true),line(side+r,bottom),
            arc(side,bottom-r,r,true),line(side,shoulder),arc(0.,-inset,side,false)
        ]);
        return 9;
    }

    let right=w-inset;
    let mid=h/2.;
    let top=inset-lift;
    let single=w<shoulder+mid;
    let left=if single {top} else {inset};
    let tangent=1.-0.55228475;
    let r=radius;
    path[0]=line(inset,mid);
    path[1]=curve(inset,left+(mid-left)*tangent,inset+r*tangent,left,inset+r,left);
    let mut n=2;
    if !single {
        path[2]=line(w-shoulder,inset);
        path[3]=curve(w-70.,inset,w-69.,top,w-50.,top);
        n+=2;
    }
    path[n]=line(right-r,top);
    path[n+1]=curve(right-r*tangent,top,right,inset+r*tangent-0.75*lift,right,mid);
    path[n+2]=arc(right-r,h-inset,r,true);
    path[n+3]=line(inset+r,h-inset);
    path[n+4]=arc(inset,mid,r,true);
    (n+5) as i32
}
