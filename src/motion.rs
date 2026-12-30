//! Dock motion in logical pixels. Each spring preserves velocity on retarget.
extern "C" {
    fn sin(x: f64) -> f64;
    fn cos(x: f64) -> f64;
    fn exp(x: f64) -> f64;
    fn sqrt(x: f64) -> f64;
}

#[repr(C)]
#[derive(Default)]
pub struct Spring { pub value: f64, velocity: f64 }

impl Spring {
    fn advance(&mut self, target: f64, dt: f64, freq: f64, damping: f64, tolerance: f64) -> bool {
        let delta=self.value-target;
        if delta==0.0 && self.velocity==0.0 { return false; }
        if dt<=0.0 { return delta.abs()>tolerance || self.velocity.abs()>tolerance*freq; }
        let decay=freq*damping;
        let wave=freq*unsafe { sqrt(1.0-damping*damping) };
        let phase=wave*dt;
        let (s,c,fade)=unsafe { (sin(phase),cos(phase),exp(-decay*dt)) };
        let v=self.velocity;
        self.value=target+fade*(delta*c+(v+decay*delta)*s/wave);
        self.velocity=fade*(v*c-(decay*v+freq*freq*delta)*s/wave);
        if (self.value-target).abs()>tolerance || self.velocity.abs()>tolerance*freq { return true; }
        self.value=target;
        self.velocity=0.0;
        false
    }
}

#[no_mangle]
pub extern "system" fn qige_spring(state: &mut Spring, target: f64, dt: f64,
    freq: f64, damping: f64, tolerance: f64) -> i32 {
    state.advance(target,dt,freq,damping,tolerance) as i32
}

#[repr(C)]
#[derive(Default)]
pub struct Target { pub zoom: f64, pub x: f64, pub y: f64, pub angle: f64 }

#[no_mangle]
pub extern "system" fn qige_step(zoom: &mut Spring, x: &mut Spring, y: &mut Spring, angle: &mut Spring,
    target: &Target, dt: f64) -> i32 {
    (zoom.advance(target.zoom,dt,38.,0.97,0.0005) |
        x.advance(target.x,dt,26.,0.78,0.05) |
        y.advance(target.y,dt,35.,0.72,0.05) |
        angle.advance(target.angle,dt,35.,0.86,0.02)) as i32
}

#[no_mangle]
pub extern "system" fn qige_hover(style: i32, distance: f64, fixed: i32, scroll: f64, width: f64,
    center: f64, art: f64, target: &mut Target) {
    use core::f64::consts::PI;
    let reach=match style { 0=>2.35, 1=>1.65, _=>1.08 };
    let t=distance.abs()/reach;
    if t>=1.0 { *target=Target{zoom:1.,x:0.,y:0.,angle:0.}; return; }
    let weight=0.5+0.5*unsafe { cos(PI*t) };
    let amount=match style { 0=>0.52,1=>0.43,3=>0.28,6=>0.24,7=>0.12,9=>0.10,_=>0.16 };
    let zoom=1.0+amount*weight;
    let mut x=if fixed!=0 { 10.0*distance*weight } else { 0.0 };
    let mut angle=0.0;
    let mut y=0.0;
    match style {
        1=>angle=9.0*unsafe { sin(distance*PI/1.65) },
        3=> { x=if fixed!=0 {-11.0} else {-20.0} * distance*weight; angle=x*0.6; }
        6=>y=-9.0*weight, 7=>y=-12.0*weight, 9=>y=-4.0*weight, _=>{}
    }
    if fixed!=0 && width>0.0 {
        let radians=angle.abs()*PI/180.;
        let half=art*zoom*unsafe { cos(radians)+sin(radians) }/2.;
        let left=scroll+half-center;
        let right=scroll+width-half-center;
        if left<=right { x=x.max(left).min(right); }
    }
    *target=Target { zoom,x,y,angle };
}
