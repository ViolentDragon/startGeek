//! Retained GDI+ paths from the launcher's 110 × 54 mascot artwork.
//! Only transforms change as the mascot walks. The GIF stream is loaded
//! lazily and never expanded into an array of decoded frame buffers.
use super::*;
use std::{f32::consts::PI, time::Duration};
#[path = "wallpaper.rs"]
mod wallpaper;

pub(super) const NAMES: [&str; 7] =
    ["夜影黑猫", "泡泡海绵", "云朵绵羊", "巡星灰狼", "蜜桃小猫", "自定义 GIF", "罗小黑"];
const MAX_GIF: usize = 2 * 1024 * 1024;

extern "system" {
    fn GdipCreatePath(fill: i32, path: &mut H) -> i32;
    fn GdipDeletePath(p: H) -> i32;
    fn GdipStartPathFigure(p: H) -> i32;
    fn GdipClosePathFigure(p: H) -> i32;
    fn GdipAddPathLine(p: H, x: f32, y: f32, end_x: f32, end_y: f32) -> i32;
    fn GdipAddPathBezier(p: H, x: f32, y: f32, a: f32, b: f32, c: f32, d: f32, end_x: f32, end_y: f32)
        -> i32;
    fn GdipAddPathEllipse(p: H, x: f32, y: f32, w: f32, h: f32) -> i32;
    fn GdipFillPath(g: H, b: H, p: H) -> i32;
    fn GdipDrawPath(g: H, pen: H, p: H) -> i32;
    fn GdipCreatePen1(color: u32, width: f32, unit: i32, pen: &mut H) -> i32;
    fn GdipSetPenLineJoin(p: H, join: i32) -> i32;
    fn GdipSetPenLineCap197819(p: H, start: i32, end: i32, dash: i32) -> i32;
    fn GdipSetPenColor(p: H, argb: u32) -> i32;
    fn GdipDeletePen(p: H) -> i32;
    fn GdipCreateSolidFill(color: u32, brush: &mut H) -> i32;
    fn GdipSetSolidFillColor(brush: H, color: u32) -> i32;
    fn GdipDeleteBrush(brush: H) -> i32;
    fn GdipCreateMatrix(matrix: &mut H) -> i32;
    fn GdipDeleteMatrix(matrix: H) -> i32;
    fn GdipSetMatrixElements(matrix: H, a: f32, b: f32, c: f32, d: f32, x: f32, y: f32) -> i32;
    fn GdipSetWorldTransform(g: H, matrix: H) -> i32;
    fn GdipResetWorldTransform(g: H) -> i32;
    fn GdipImageSelectActiveFrame(image: H, dimension: &Guid, frame: u32) -> i32;
    fn GdipImageGetFrameCount(image: H, dimension: &Guid, count: &mut u32) -> i32;
    fn GetWindowLongW(hwnd: H, index: i32) -> i32;
    fn SetWindowLongW(hwnd: H, index: i32, value: i32) -> i32;
    fn SystemParametersInfoW(action: u32, arg: u32, value: *const u16, flags: u32) -> i32;
}

// The frame dimension GUID is in Win32 memory order.
#[repr(C)]
struct Guid(u32, u16, u16, [u8; 8]);
const TIME: Guid = Guid(0x6aedbd6d, 0x3fb5, 0x418a, [0x83, 0xa6, 0x7f, 0x45, 0x22, 0x9d, 0xc8, 0x72]);

#[derive(Clone, Copy)]
struct Transform(f32, f32, f32, f32, f32, f32);
impl Transform {
    fn translate(self, x: f32, y: f32) -> Self {
        let Self(a, b, c, d, tx, ty) = self;
        Self(a, b, c, d, tx + x * a + y * c, ty + x * b + y * d)
    }
    fn scale(self, x: f32, y: f32) -> Self {
        let Self(a, b, c, d, tx, ty) = self;
        Self(a * x, b * x, c * y, d * y, tx, ty)
    }
    fn at(self, x: f32, y: f32, degrees: f32) -> Self {
        let Self(a, b, c, d, tx, ty) = self.translate(x, y);
        let (s, co) = degrees.to_radians().sin_cos();
        Self(a * co + c * s, b * co + d * s, c * co - a * s, d * co - b * s, tx, ty).translate(-x, -y)
    }
    fn apply(self, g: H, m: H) {
        unsafe {
            GdipSetMatrixElements(m, self.0, self.1, self.2, self.3, self.4, self.5);
            GdipSetWorldTransform(g, m);
        }
    }
}
struct Shape {
    path: H,
    brush: H,
    pen: H,
    fill: u32,
    stroke: u32,
}
impl Drop for Shape {
    fn drop(&mut self) {
        unsafe {
            if self.path != 0 {
                GdipDeletePath(self.path);
            }
            if self.brush != 0 {
                GdipDeleteBrush(self.brush);
            }
            if self.pen != 0 {
                GdipDeletePen(self.pen);
            }
        }
    }
}
#[derive(Default)]
struct Part(Vec<Shape>);
impl Part {
    fn shape(&mut self, fill: u32, stroke: u32, width: f32) -> H {
        let mut s = Shape { path: 0, brush: 0, pen: 0, fill, stroke };
        unsafe {
            if GdipCreatePath(0, &mut s.path) != 0 {
                return 0;
            }
            if fill != 0 {
                GdipCreateSolidFill(fill | 0xff000000, &mut s.brush);
            }
            if stroke != 0 && GdipCreatePen1(stroke | 0xff000000, width, 0, &mut s.pen) == 0 {
                GdipSetPenLineJoin(s.pen, 2);
                GdipSetPenLineCap197819(s.pen, 2, 2, 2);
            }
        }
        let path = s.path;
        self.0.push(s);
        path
    }
    fn dot(&mut self, x: f32, y: f32, rx: f32, ry: f32, fill: u32) {
        let p = self.shape(fill, 0, 0.);
        if p != 0 {
            unsafe {
                GdipAddPathEllipse(p, x - rx, y - ry, rx * 2., ry * 2.);
            }
        }
    }
    /// Only used for these static paths. A quadratic is represented exactly
    /// by a cubic with both control points two thirds of the way to its apex.
    fn path(&mut self, data: &str, fill: u32, stroke: u32, width: f32) {
        let p = self.shape(fill, stroke, width);
        if p == 0 {
            return;
        }
        let (mut x, mut y) = (0f32, 0f32);
        let mut tokens = data.split_ascii_whitespace();
        let point = |s: &str| {
            let (x, y) = s.split_once(',').unwrap();
            (x.parse::<f32>().unwrap(), y.parse::<f32>().unwrap())
        };
        while let Some(token) = tokens.next() {
            let op = token.as_bytes()[0];
            unsafe {
                if op == b'Z' {
                    GdipClosePathFigure(p);
                    continue;
                }
                let (a, b) = point(&token[1..]);
                let (end_x, end_y) = match op {
                    b'M' => {
                        GdipStartPathFigure(p);
                        (a, b)
                    }
                    b'L' => {
                        GdipAddPathLine(p, x, y, a, b);
                        (a, b)
                    }
                    b'Q' => {
                        let (u, v) = point(tokens.next().unwrap());
                        GdipAddPathBezier(
                            p,
                            x,
                            y,
                            (x + 2. * a) / 3.,
                            (y + 2. * b) / 3.,
                            (u + 2. * a) / 3.,
                            (v + 2. * b) / 3.,
                            u,
                            v,
                        );
                        (u, v)
                    }
                    b'C' => {
                        let (c, d) = point(tokens.next().unwrap());
                        let (u, v) = point(tokens.next().unwrap());
                        GdipAddPathBezier(p, x, y, a, b, c, d, u, v);
                        (u, v)
                    }
                    _ => unreachable!(),
                };
                x = end_x;
                y = end_y;
            }
        }
    }
    fn paint(&self, g: H, m: H, t: Transform, opacity: u32) {
        if self.0.is_empty() || opacity == 0 {
            return;
        }
        t.apply(g, m);
        unsafe {
            for s in &self.0 {
                if s.brush != 0 {
                    if opacity != 255 {
                        GdipSetSolidFillColor(s.brush, (opacity << 24) | s.fill);
                    }
                    GdipFillPath(g, s.brush, s.path);
                    if opacity != 255 {
                        GdipSetSolidFillColor(s.brush, 0xff000000 | s.fill);
                    }
                }
                if s.pen != 0 {
                    if opacity != 255 {
                        GdipSetPenColor(s.pen, (opacity << 24) | s.stroke);
                    }
                    GdipDrawPath(g, s.pen, s.path);
                    if opacity != 255 {
                        GdipSetPenColor(s.pen, 0xff000000 | s.stroke);
                    }
                }
            }
        }
    }
}

#[derive(Default)]
struct Art {
    id: usize,
    matrix: H,
    shadow: Part,
    body: Part,
    head: Part,
    eyes: Part,
    tail: Part,
    front: Part,
    back: Part,
    friend: Part,
}
impl Drop for Art {
    fn drop(&mut self) {
        if self.matrix != 0 {
            unsafe {
                GdipDeleteMatrix(self.matrix);
            }
        }
    }
}
impl Art {
    fn new(id: usize) -> Self {
        let mut art = Self::default();
        art.id = id;
        unsafe {
            GdipCreateMatrix(&mut art.matrix);
        }
        let [coat, shade, light, ink] = match id {
            1 => [0xffd266, 0xd99a41, 0xfff1b0, 0x714e36],
            2 => [0xfff5e7, 0xdbccdc, 0xf5d6c0, 0x635469],
            3 => [0x91a9c2, 0x617b97, 0xeff4fa, 0x34465e],
            4 => [0xffbd99, 0xd98e73, 0xfff0d8, 0x724e53],
            6 => [0x101010, 0x202020, 0xf8f8f8, 0x565656],
            _ => [0x535879, 0x383c58, 0xdddff0, 0x272b41],
        };
        art.shadow.dot(31., 49., 18., 1.7, if id == 6 { 0x222222 } else { 0x414e68 });

        for (far, d) in [(false, &mut art.front), (true, &mut art.back)] {
            let color = if far { shade } else { coat };
            match id {
                6 => {
                    d.path("M-3,-2 Q0,-4 3,0 L3,5 Q6,6 6,8 Q6,10 1,10 Q-4,10 -4,7 Z", color, ink, 0.75);
                }
                1 => {
                    d.path("M-2,0 L2,0 L3,8 L-1,8 Z", color, ink, 1.25);
                    d.path("M-2,7 Q0,6 2,7 Q6,6 7,10 Q7,12 4,12 L-2,12 Z", ink, 0, 1.25);
                }
                _ => {
                    d.path("M-3,-2 Q1,-3 3,0 L2.5,6 Q7,7 6,10 Q5,12 -2,11 Q-4,10 -3.5,6 Z", color, ink, 1.25);
                    d.path(
                        "M-3,8 Q1,9 3,7.5 Q6,7.5 6,10 Q6,12 -1,11 Q-3,11 -3,8 Z",
                        if id == 2 {
                            ink
                        } else if far {
                            shade
                        } else {
                            light
                        },
                        0,
                        1.25,
                    );
                }
            }
        }
        let d = &mut art.tail;
        match id {
            6 => {
                d.path("M20,37 C14,40 5,37 2,33 C-2,28 0,21 5,19 C8,18 9,21 6,22 C3,24 4,28 7,30 C10,33 15,33 20,31 Z",coat,ink,0.9);
            }
            1 => {
                d.path("M21,28 Q13,32 12,24 Q10,20 8,23 Q7,28 10,32 Q14,38 22,33 Z", coat, ink, 1.25);
                d.dot(10., 21., 2., 2., light);
            }
            2 => {
                d.path("M19,30 C14,24 10,26 10,29 C4,29 5,37 11,37 Q18,39 20,34 Z", light, ink, 1.25);
            }
            3 => {
                d.path("M21,34 C13,34 11,27 4,26 Q6,29 3,31 L1,38 L6,36 Q15,46 23,37 Z", shade, ink, 1.25);
                d.path("M4,26 Q10,27 12,31 L9,32 L11,35 L6,33 L2,37 L4,31 Z", light, 0, 1.25);
            }
            _ => {
                d.path("M19,36 C10,42 3,35 4,26 C5,19 3,18 4,15 C6,11 11,14 11,20 C11,26 8,31 13,32 Q16,33 19,30 Z",coat,ink,1.25);
                d.path(
                    "M4,20 Q4,18 4,15 C6,11 11,14 11,20 Q8,22 4,20 Z",
                    if id == 4 { light } else { 0x9097BF },
                    0,
                    1.25,
                );
            }
        }
        let d = &mut art.body;
        match id {
            6 => {
                d.path(
                    "M15,34 C16,27 23,24 31,25 C41,25 47,31 46,37 C45,42 37,44 28,43 C18,43 14,39 15,34 Z",
                    coat,
                    ink,
                    0.9,
                );
            }
            1 => {
                d.path("M24,17 Q30,14 36,17 Q41,14 47,17 L49,32 Q48,40 42,41 L24,40 Q19,39 20,34 L20,22 Q20,18 24,17 Z",coat,ink,1.25);
                d.path("M20,33 Q32,36 48,32 L47,38 Q34,43 21,38 Z", 0x77A7B0, ink, 1.25);
                d.dot(25., 28., 2.4, 1.9, shade);
                d.dot(29., 21., 1.5, 1.7, shade);
            }
            2 => {
                d.path("M14,35 C9,31 12,25 16,25 C15,20 21,17 25,19 C29,14 34,16 37,19 C44,17 49,21 48,26 C55,29 53,36 49,38 C47,45 41,44 38,43 C33,47 27,43 25,43 C18,46 13,42 14,35 Z",coat,ink,1.25);
                d.path("M18,28 Q18,24 22,24 M24,22 Q27,19 30,22 M19,36 Q20,39 24,38", 0, shade, 1.5);
            }
            _ => {
                d.path("M14,31 C16,24 23,23 31,24 Q39,25 43,23 Q51,25 50,32 C48,39 44,42 36,42 L24,42 Q13,42 14,31 Z",coat,ink,1.25);
                d.path("M23,37 Q30,39 35,37 Q43,36 47,31 Q48,40 37,42 L26,42 Z", light, 0, 1.25);
                if id == 4 {
                    d.path("M19,27 Q22,24 26,25 L24,31 Z M27,25 L32,25 L30,30 Z", shade, 0, 1.25);
                }
                if id == 0 {
                    d.path(
                        "M24,27 L25,29.5 L28,30 L25.5,31.4 L25,34 L23.6,31.6 L21,31 L23,29.6 Z",
                        0xD6CBFF,
                        0,
                        1.25,
                    );
                }
            }
        }
        let d = &mut art.head;
        match id {
            6 => {
                d.path("M26,22 Q26,17 30,13 Q24,9 24,3.5 Q24,2 26,2.7 Q34,4 39,10 Q46,8 54,10 Q60,4 68,2.7 Q70,2 70,4.5 Q69,11 65,15 Q70,21 68,28 C66,35 58,38 47,38 C34,38 24,32 26,22 Z",coat,ink,0.9);
                d.path("M27,5.5 Q32,6.5 36,10.7 Q32,10.9 31,12 Q28,9.4 27,5.5 Z M58,10.7 Q62,6.6 67,5.5 Q66,9.6 63.5,12.5 Q61,11.2 58,10.7 Z",0x3B3B3B,0,1.25);
                d.path("M45.5,32 Q47.2,31.2 49,32 L47.3,34 Z", 0x717171, 0, 1.25);
            }
            1 => {
                d.path("M31,9 Q34,5 39,7 Q43,4 48,7 Q55,5 57,10 Q59,13 57,17 Q60,23 56,27 Q55,32 48,31 Q42,34 37,31 Q30,32 30,26 Q26,22 29,17 Q27,12 31,9 Z",coat,ink,1.25);
                d.dot(33., 12., 2.4, 2., shade);
                d.dot(55., 13., 1.6, 2., shade);
                d.dot(34., 25., 1.7, 1.2, shade);
                d.path("M40,25 Q44,30 50,25", 0, ink, 1.25);
                d.dot(51., 23.6, 2.6, 1.4, 0xED9677);
            }
            _ => {
                if id == 2 {
                    d.path(
                        "M36,16 Q43,12 50,15 Q56,16 56,22 Q60,25 55,29 Q47,34 39,30 Q33,27 36,16 Z",
                        light,
                        ink,
                        1.25,
                    );
                    d.path("M39,17 Q36,18 32,25 Q28,29 26,24 Q25,18 33,15 Z", shade, ink, 1.25);
                    d.path("M34,17 C29,15 32,9 36,10 C36,5 42,5 45,7 C51,4 55,8 54,11 C59,14 54,18 51,17 Q47,21 43,17 Q37,21 34,17 Z",coat,ink,1.25);
                } else {
                    d.path(if id==3 {"M32,19 L31,4 L40,11 Q44,9 48,12 L54,3 L55,18 L60,22 L56,24 L60,25 Q54,33 45,33 Q34,32 29,25 L33,25 L29,22 Z"}else{"M31,21 L32,6 Q32,4 34,6 L40,12 Q45,10 48,12 L54,6 Q56,4 56,8 L55,19 Q61,26 55,30 Q48,36 37,31 Q30,30 30,24 Z"},coat,ink,1.5);
                    d.path(
                        "M34,9 L38,13 L34,15 Z M50,14 L54,9 L53,16 Z",
                        if id == 0 { 0xB29AC1 } else { 0xECA5AB },
                        0,
                        1.25,
                    );
                    d.path(
                        if id == 3 {
                            "M34,22 L40,25 L43,21 Q47,27 52,22 L58,23 Q57,31 47,32 Q38,32 34,22 Z"
                        } else {
                            "M39,26 Q41,23 45,25 Q49,22 53,24 Q57,23 57,26 Q54,32 46,32 Q40,31 39,26 Z"
                        },
                        light,
                        0,
                        1.25,
                    );
                    if id == 3 {
                        d.path(
                            "M34,29 Q43,34 51,31 L46,37 L42,35 L38,39 L37,34 L33,33 Z",
                            0x69C8C9,
                            ink,
                            1.25,
                        );
                    }
                    if id == 4 {
                        d.path("M38,13 Q41,11 44,12 L42,17 Z M45,12 L48,12 L47,16 Z", shade, 0, 1.25);
                    }
                }
                d.path("M48,24 Q51,23 53,24 L50.8,26.5 Q50,27 48,24 Z", ink, 0, 1.25);
                d.path("M50.5,26.2 Q49,29 47,27.8", 0, ink, 0.9);
                d.dot(39., 25., 2.2, 1.2, if id == 0 { 0xB48FA5 } else { 0xECA5A0 });
            }
        }
        let d = &mut art.eyes;
        if id == 6 {
            d.dot(36.9, 23., 9.4, 9.2, light);
            d.dot(56.5, 23., 9.35, 9.2, light);
            d.dot(38.2, 23.6, 2.4, 2.4, coat);
            d.dot(57.8, 23.6, 2.4, 2.4, coat);
            let d = &mut art.friend;
            d.path("M1,43 Q1,38.5 5.5,38.5 Q10,38.5 10,43 Q10,47.5 5.5,47.5 Q1,47.5 1,43 Z", coat, ink, 0.75);
            d.dot(3.8, 42.5, 1.3, 1.3, light);
            d.dot(7.2, 42.5, 1.3, 1.3, light);
        } else {
            let eye_color = if id == 0 { 0xbef4c4 } else { ink };
            let glint = if id == 0 { ink } else { 0xffffff };
            d.dot(42.5, 20.5, 2.0, 2.8, eye_color);
            d.dot(53., 20.3, 1.65, 2.35, eye_color);
            d.dot(43., 19.6, 0.7, 0.85, glint);
            d.dot(53.3, 19.6, 0.55, 0.63, glint);
        }
        art
    }
    fn paint(&self, c: &Canvas, r: Rect, seconds: f32) {
        let (g, m, id) = (c.graphics(), self.matrix, self.id);
        if m == 0 {
            return;
        }
        let phase = seconds % 8.8;
        let beat = phase % 4.4;
        let left = phase >= 4.4;
        let progress = ((beat - 0.18) / 2.55).clamp(0., 1.);
        let travel = progress - (progress * 2. * PI).sin() / (2. * PI);
        let stride = (progress * 6. * PI).sin();
        let play = ((beat - 2.83).clamp(0., 1.) * PI).sin().max(0.);
        let hop = if id == 2 || id == 1 { 5.8 } else { 1.6 } * play;
        let lift = stride.abs() * if id == 2 { 2.7 } else { 1.6 } + hop;
        let travel = if left { 1. - travel } else { travel };
        let x = if id == 6 { 5. + 32. * travel } else { 4. + 43. * travel };
        let k = (r.w() as f32 / 110.).min(r.h() as f32 / 54.) * c.dpi;
        let base = Transform(
            k,
            0.,
            0.,
            k,
            (r.x + r.right) as f32 * c.dpi / 2. - 55. * k,
            (r.y + r.bottom) as f32 * c.dpi / 2. - 27. * k,
        )
        .translate(x, 0.);
        self.shadow.paint(g, m, base.translate(31., 0.).scale(1. - hop / 18., 1.).translate(-31., 0.), 102);
        let mut t = base.translate(0., -lift);
        if left {
            t = t.translate(if id == 6 { 69. } else { 64. }, 0.).scale(-1., 1.);
        }
        let swing = if id == 3 { 37. } else { 29. } * stride;
        let paw = -swing - if matches!(id, 0 | 4 | 6) { 56. * play } else { 0. };
        self.back.paint(g, m, t.translate(22., 38.).at(0., 0., -swing), 255);
        self.back.paint(g, m, t.translate(43., 38.).at(0., 0., swing), 255);
        self.tail.paint(
            g,
            m,
            t.at(17., 32., 7. * (seconds * 4.7).sin() + if id == 3 { -14. } else { 17. } * play),
            255,
        );
        if id == 6 && play > 0.04 {
            self.friend.paint(g, m, t.translate(-2. * play, -5. * play), (play * 5. * 255.).min(255.) as u32);
        }
        self.body.paint(g, m, t, 255);
        self.front.paint(g, m, t.translate(19., 37.).at(0., 0., swing), 255);
        self.front.paint(g, m, t.translate(39., 37.).at(0., 0., paw), 255);
        let nod = 2.7 * stride
            + match id {
                3 => -17.,
                6 => 4.,
                _ => 8.,
            } * play;
        let head = t.at(42., 29., nod);
        self.head.paint(g, m, head, 255);
        let eye_y = if id == 6 { 23. } else { 20.5 };
        let blink = (0.10 + (beat - 3.53).abs() * 10.).min(1.);
        self.eyes.paint(g, m, head.translate(0., eye_y).scale(1., blink).translate(0., -eye_y), 255);
        unsafe {
            GdipResetWorldTransform(g);
        }
    }
}

#[cfg(native_test)]
fn encode(data: &[u8]) -> String {
    const B64: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(data.len().div_ceil(3) * 4);
    for chunk in data.chunks(3) {
        let n = (chunk[0] as u32) << 16
            | (chunk.get(1).copied().unwrap_or(0) as u32) << 8
            | chunk.get(2).copied().unwrap_or(0) as u32;
        for j in 0..4 {
            out.push(if j > chunk.len() { '=' } else { B64[((n >> (18 - 6 * j)) & 63) as usize] as char });
        }
    }
    out
}
fn decode(data: &str) -> Option<Vec<u8>> {
    if data.is_empty() || data.len() > MAX_GIF.div_ceil(3) * 4 || data.len() % 4 != 0 {
        return None;
    }
    let mut out = Vec::with_capacity(data.len() / 4 * 3);
    for (i, chunk) in data.as_bytes().chunks_exact(4).enumerate() {
        let mut n = 0;
        let mut size = 3;
        for (j, &byte) in chunk.iter().enumerate() {
            let v = match byte {
                b'=' if j >= 2 && i * 4 + 4 == data.len() => {
                    size -= 1;
                    0
                }
                _ if size < 3 => return None,
                b'A'..=b'Z' => byte - b'A',
                b'a'..=b'z' => byte - b'a' + 26,
                b'0'..=b'9' => byte - b'0' + 52,
                b'+' => 62,
                b'/' => 63,
                _ => return None,
            };
            n = (n << 6) | (v as u32);
        }
        out.extend_from_slice(&n.to_be_bytes()[1..1 + size]);
    }
    (out.len() <= MAX_GIF).then_some(out)
}

/// Enforce dimensions and frame count before passing bytes to the decoder.
/// GIF delays are in units of 10ms. Keep zero-duration frames from spinning.
fn gif_delays(data: &[u8]) -> Option<Vec<Duration>> {
    fn word(s: &[u8], i: usize) -> usize {
        u16::from_le_bytes([s[i], s[i + 1]]) as usize
    }
    fn colors(flags: u8) -> usize {
        if flags & 128 != 0 {
            6 << (flags & 7)
        } else {
            0
        }
    }
    if data.len() > MAX_GIF || data.len() < 13 || !matches!(&data[..6], b"GIF87a" | b"GIF89a") {
        return None;
    }
    let (w, h) = (word(data, 6), word(data, 8));
    if !matches!(w, 1..=512) || !matches!(h, 1..=512) {
        return None;
    }
    let mut at = 13 + colors(data[10]);
    let mut delays = Vec::new();
    let mut delay = 10;
    loop {
        let block = *data.get(at)?;
        at += 1;
        match block {
            0x3b => return (!delays.is_empty()).then_some(delays),
            0x21 => {
                if *data.get(at)? == 0xf9 {
                    let gce = data.get(at..at + 7)?;
                    if gce[1] != 4 || gce[6] != 0 {
                        return None;
                    }
                    delay = word(gce, 3).clamp(4, 200);
                }
                at += 1;
            }
            0x2c => {
                let header = data.get(at..at + 9)?;
                let (fw, fh) = (word(header, 4), word(header, 6));
                if delays.len() >= 120
                    || fw == 0
                    || fh == 0
                    || fw + word(header, 0) > w
                    || fh + word(header, 2) > h
                {
                    return None;
                }
                delays.push(Duration::from_millis(delay as u64 * 10));
                delay = 10;
                at += 10 + colors(header[8]);
            }
            _ => return None,
        }
        loop {
            let len = *data.get(at)? as usize;
            at += 1 + len;
            if len == 0 {
                break;
            }
        }
    }
}
struct Gif {
    picture: Picture,
    delays: Vec<Duration>,
    frame: usize,
}
impl Gif {
    fn load(data: &[u8]) -> Option<Self> {
        let delays = gif_delays(data)?;
        let picture = Picture::load(data)?;
        let mut count = 0;
        if unsafe { GdipImageGetFrameCount(picture.image, &TIME, &mut count) } != 0
            || count as usize != delays.len()
        {
            return None;
        }
        Some(Self { picture, delays, frame: 0 })
    }
    fn next(&mut self) {
        self.select((self.frame + 1) % self.delays.len());
    }
    fn select(&mut self, frame: usize) {
        self.frame = frame.min(self.delays.len() - 1);
        if unsafe { GdipImageSelectActiveFrame(self.picture.image, &TIME, self.frame as u32) } != 0 {
            self.delays.truncate(1);
            self.frame = 0;
        }
    }
}
enum Preview {
    Vector(Art),
    Bitmap(Gif, Instant),
}
#[derive(Default)]
pub(super) struct Pet {
    preview: RefCell<Option<Preview>>,
    art: Option<Art>,
    gif: Option<Gif>,
    selected: Option<(usize, usize, usize)>,
    epoch: Option<Instant>,
    elapsed: Duration,
    saved_frame: usize,
    remaining: Option<Duration>,
    next: Option<Instant>,
    dragging: Option<Drag>,
    shift: i32,
    travel: Cell<i32>,
    sticky: Option<(H, Rect)>,
    wallpaper_enabled: bool,
    hint_since: Option<Instant>,
    popup: Option<(&'static str, Instant)>,
    wallpaper: Option<std::sync::mpsc::Receiver<&'static str>>,
    changing: Option<WallJob>,
}
struct WallJob {
    cancel: std::sync::Arc<std::sync::atomic::AtomicBool>,
    source: u32,
}
impl Drop for WallJob {
    fn drop(&mut self) {
        self.cancel.store(true, std::sync::atomic::Ordering::Release);
    }
}
pub(super) fn wall_source(cfg: &Value) -> u32 {
    if cfg.flag("UseWallpaperEngine") {
        17
    } else if cfg.flag("RustOnlineWallpaper") {
        18
    } else if cfg.text("RustWallpaperFolder").is_empty() {
        8
    } else {
        7
    }
}
struct Drag {
    surface: usize,
    start: Point,
    origin: Rect,
    moved: bool,
}
impl Pet {
    fn sync(&mut self, config: &Value, active: bool, animate: bool) {
        if self.changing.as_ref().is_some_and(|job| job.source != wall_source(config))
            || config.flag("DisablePetWallpaper")
            || config.flag("HideIsland") && !config.flag("RustPet")
        {
            if self.changing.take().is_some() {
                self.wallpaper = None;
            }
        }
        let id = config.num("IslandMascot", 0).clamp(0, 6) as usize;
        let data: &[u8] = match config.get("IslandMascotGif") {
            Value::Image(bytes) if id == 5 => bytes,
            _ => &[],
        };
        let selection = (id, data.as_ptr() as usize, data.len());
        self.wallpaper_enabled = !config.flag("DisablePetWallpaper");
        let now = Instant::now();
        if self.selected != Some(selection) {
            self.selected = Some(selection);
            self.gif = None;
            self.art = None;
            self.saved_frame = 0;
            self.epoch = None;
            self.elapsed = Duration::ZERO;
            self.remaining = None;
            self.next = None;
        }
        // A hidden island keeps just its timeline, not decoded GIFs, native
        // paths or a running timer. Reduced motion also freezes the pose.
        if !active || !animate {
            if let Some(epoch) = self.epoch.take() {
                self.elapsed += now.saturating_duration_since(epoch);
            }
            if let Some(next) = self.next.take() {
                self.remaining = Some(next.saturating_duration_since(now));
            }
        }
        if !active {
            self.art = None;
            if let Some(gif) = self.gif.take() {
                self.saved_frame = gif.frame;
            }
            self.sticky = None;
            self.hint_since = None;
            self.popup = None;
            self.dragging = None;
            self.shift = 0;
            return;
        }
        if self.gif.is_none() && self.art.is_none() {
            self.gif = if id == 5 { Gif::load(data) } else { None };
            if let Some(gif) = &mut self.gif {
                if self.saved_frame != 0 {
                    gif.select(self.saved_frame);
                }
            }
            self.art = if self.gif.is_none() { Some(Art::new(if id == 5 { 0 } else { id })) } else { None };
        }
        if animate && self.epoch.is_none() {
            self.epoch = Some(now);
            self.next = self.delay().map(|d| {
                self.remaining = self.remaining.map(|remaining| remaining.min(d));
                now + self.remaining.unwrap_or(d)
            });
        }
    }
    fn delay(&self) -> Option<Duration> {
        if let Some(gif) = &self.gif {
            if gif.delays.len() < 2 {
                return None;
            }
            return Some(gif.delays[gif.frame]);
        }
        self.art.as_ref().map(|_| Duration::from_millis(50))
    }
    pub(super) fn tick(&mut self, now: Instant) -> bool {
        let mut dirty = false;
        if let Some(receiver) = &self.wallpaper {
            match receiver.try_recv() {
                Ok(message) => {
                    self.feedback(message);
                    self.wallpaper = None;
                    self.changing = None;
                    dirty = true;
                }
                Err(std::sync::mpsc::TryRecvError::Disconnected) => {
                    self.wallpaper = None;
                    self.changing = None;
                }
                _ => {}
            }
        }
        if self.popup.is_some_and(|(_, end)| now >= end) {
            self.popup = None;
            dirty = true;
        }
        if self.next.is_some_and(|next| now >= next) {
            self.remaining = None;
            if let Some(gif) = self.gif.as_mut() {
                gif.next();
            }
            self.next = self.delay().map(|d| now + d);
            dirty = true;
        }
        if self.hint_since.is_some_and(|t| now.saturating_duration_since(t) >= Duration::from_millis(320)) {
            self.hint_since = None;
            if self.popup.is_none() && self.dragging.is_none() {
                self.feedback("左拖常驻，右拖贴边");
                dirty = true;
            }
        }
        dirty
    }
    pub(super) fn interval(&self) -> Option<u32> {
        if self.popup.is_some() || self.wallpaper.is_some() || self.hint_since.is_some() {
            return Some(50);
        }
        self.next.and_then(|_| self.remaining.or_else(|| self.delay())).map(|d| d.as_millis().max(10) as u32)
    }
    fn feedback(&mut self, s: &'static str) {
        self.popup = Some((s, Instant::now() + Duration::from_millis(1900)));
    }
    fn draw(&self, c: &Canvas, b: Rect) {
        if let Some(gif) = &self.gif {
            c.picture(b, &gif.picture, 1);
        } else if let Some(art) = &self.art {
            let elapsed = self.elapsed + self.epoch.map_or(Duration::ZERO, |epoch| epoch.elapsed());
            art.paint(c, b, elapsed.as_secs_f32());
        }
    }
    pub(super) fn pressed(&self) -> bool {
        self.dragging.is_some()
    }
    pub(super) fn retain_hit(&self, hits: &mut Hits, p: Point) {
        // Other controls are drawn after the pet, so an old screen-space hit
        // can temporarily overlap them during expansion. Keep that one hit on
        // top only while the pointer remains over its original location.
        if self.sticky.is_some() {
            if let Some(index) = hits.iter().position(|(r, a)| *a == A::Pet(0) && r.inside(p)) {
                hits[index..].rotate_left(1);
            }
        }
    }
    fn handle(header: Rect, left: bool, shift: i32) -> (Rect, Rect) {
        let travel = (header.w() - 75).max(1);
        let x = header.x + 8 + (if left { shift } else { travel + shift }).clamp(0, travel);
        let y = header.y + header.h() / 2;
        (rect(x, y - 16, 59, 32), rect(x, y - 20, 59, 40))
    }
    fn local_sticky(screen: Rect, host: Rect, dpi: f32) -> Rect {
        rect(screen.x - host.x, screen.y - host.y, screen.w(), screen.h()).scaled(1. / dpi)
    }
    pub(super) fn header(
        &self,
        c: &Canvas,
        hits: &mut Hits,
        left: bool,
        expanded: bool,
        detached: bool,
        header: Rect,
    ) -> bool {
        if detached {
            return false;
        }
        // Coordinates are the actual header bounds, excluding the shoulders.
        // The header may sit at the bottom or move as the card height changes.
        let travel = (header.w() - 75).max(1);
        self.travel.set(travel);
        let (b, hit) = Self::handle(header, left, self.shift);
        let moving = self.dragging.as_ref().is_some_and(|d| d.moved && d.surface == ISLAND);
        if moving {
            let track = rect(header.x + 37, header.bottom - 6, travel, 2);
            c.tint(track, 1, 0xffffff, 31);
            let delta = self.shift.abs().min(travel);
            let done = 2 * delta >= travel;
            c.fill(rect(if left { track.x } else { track.right - delta }, track.y, delta, 2), 1, 0x84e9c2);
            let caption = match (left, done) {
                (true, true) => "松开，贴边隐藏",
                (false, true) => "松开，始终显示",
                (true, false) => "向右拖动 →",
                _ => "← 向左拖动",
            };
            let x = if left == done { header.x + 16 } else { header.right - 136 };
            c.center(rect(x, header.y, 120, header.h()), caption, 13, 0x84e9c2);
        }
        self.draw(c, b);
        if let Some((h, screen)) = self.sticky.filter(|_| expanded && !moving) {
            hits.push((Self::local_sticky(screen, bounds(h), c.dpi), A::Pet(0)));
        }
        hits.push((hit, A::Pet(0)));
        if let Some((text, _)) = self.popup {
            let lines = if text == "左拖常驻，右拖贴边" {
                if self.wallpaper_enabled {
                    ("单击换桌面壁纸", text)
                } else if left {
                    ("把我拖到右边，我就贴边藏好", "拖回左边，我会一直显示")
                } else {
                    ("把我拖到左边，我会一直显示", "拖回右边，我就贴边藏好")
                }
            } else {
                (text, "")
            };
            let x = if left { b.right + 5 } else { header.x + 6 };
            let width = (header.w() - 78).max(1);
            let desired = if lines.1.is_empty() {
                (lines.0.chars().count() as i32 * 12 + 24).max(110)
            } else if self.wallpaper_enabled {
                146
            } else {
                182
            };
            let w = desired.min(width);
            let h = if lines.1.is_empty() { 28 } else { 40 };
            let bubble = rect(if left { x } else { b.x - w - 5 }, header.y + (header.h() - h) / 2, w, h);
            c.fill(bubble, 12, 0xf9fafc);
            let tip = if left { bubble.x - 3 } else { bubble.right - 3 };
            c.fill(rect(tip, bubble.y + h / 2 - 3, 6, 6), 3, 0xf9fafc);
            if lines.1.is_empty() {
                c.center(bubble.inset(4), lines.0, 12, 0x1a2226);
            } else {
                for (line, y) in [(lines.0, bubble.y + 3), (lines.1, bubble.y + 19)] {
                    c.center(rect(bubble.x, y, bubble.w(), 17), line, 12, 0x1a2226);
                }
            }
            return true;
        }
        moving
    }
}

// Use the existing Steam installation only. Only open locally installed
// wallpaper projects and pass the path as an argument, never as a command.
mod engine {
    use super::*;
    use std::{
        fs,
        io::Read,
        os::windows::{io::AsRawHandle, process::CommandExt},
        process::{Command, Stdio},
        sync::atomic::{AtomicBool, Ordering},
    };
    #[repr(C)]
    struct ProcessEntry {
        size: u32,
        usage: u32,
        pid: u32,
        heap: usize,
        module: u32,
        threads: u32,
        parent: u32,
        priority: i32,
        flags: u32,
        name: [u16; 260],
    }
    extern "system" {
        fn CreateToolhelp32Snapshot(flags: u32, pid: u32) -> H;
        fn Process32FirstW(snapshot: H, entry: &mut ProcessEntry) -> i32;
        fn Process32NextW(snapshot: H, entry: &mut ProcessEntry) -> i32;
        fn OpenProcess(access: u32, inherit: i32, pid: u32) -> H;
        fn QueryFullProcessImageNameW(proc: H, flags: u32, path: *mut u16, n: &mut u32) -> i32;
        fn GetFileVersionInfoSizeW(path: *const u16, handle: &mut u32) -> u32;
        fn GetFileVersionInfoW(path: *const u16, handle: u32, size: u32, buf: *mut u8) -> i32;
        fn VerQueryValueW(data: *const u8, sub: *const u16, p: &mut *const u16, n: &mut u32) -> i32;
        fn ShellExecuteW(h: H, verb: H, path: *const u16, params: H, dir: H, show: i32) -> H;
    }
    fn product(path: &[u16]) -> bool {
        unsafe {
            let n = GetFileVersionInfoSizeW(path.as_ptr(), &mut 0);
            if !(1..=1048576).contains(&n) {
                return false;
            }
            let mut data = vec![0u8; n as usize];
            if GetFileVersionInfoW(path.as_ptr(), 0, n, data.as_mut_ptr()) == 0 {
                return false;
            }
            let mut p = std::ptr::null();
            let mut len = 0;
            if VerQueryValueW(data.as_ptr(), wide(r"\VarFileInfo\Translation").as_ptr(), &mut p, &mut len)
                == 0
                || p.is_null()
                || !(4..=1024).contains(&len)
            {
                return false;
            }
            let table = std::slice::from_raw_parts(p, len as usize / 2);
            for pair in table.chunks_exact(2) {
                let name = wide(&format!(r"\StringFileInfo\{:04x}{:04x}\ProductName", pair[0], pair[1]));
                if VerQueryValueW(data.as_ptr(), name.as_ptr(), &mut p, &mut len) != 0
                    && !p.is_null()
                    && len < 256
                    && string(std::slice::from_raw_parts(p, len as usize)) == "Wallpaper Engine"
                {
                    return true;
                }
            }
        }
        false
    }
    pub(super) fn active() -> Option<PathBuf> {
        unsafe {
            let snapshot = CreateToolhelp32Snapshot(2, 0);
            if snapshot == -1 {
                return None;
            }
            let mut entry: ProcessEntry = std::mem::zeroed();
            entry.size = std::mem::size_of::<ProcessEntry>() as u32;
            let mut ok = Process32FirstW(snapshot, &mut entry);
            let mut result = None;
            while ok != 0 {
                let name = string(&entry.name).to_ascii_lowercase();
                if matches!(name.as_str(), "wallpaper32.exe" | "wallpaper64.exe") {
                    let h = OpenProcess(0x1000, 0, entry.pid);
                    if h != 0 {
                        let mut path = [0u16; 1024];
                        let read = QueryFullProcessImageNameW(h, 0, path.as_mut_ptr(), &mut 1024) != 0;
                        CloseHandle(h);
                        let text = string(&path);
                        if read
                            && text
                                .to_ascii_lowercase()
                                .ends_with(&format!(r"\steamapps\common\wallpaper_engine\{name}"))
                            && product(&path)
                        {
                            result = Some(PathBuf::from(text));
                            break;
                        }
                    }
                }
                ok = Process32NextW(snapshot, &mut entry);
            }
            CloseHandle(snapshot);
            result
        }
    }
    pub(super) fn control(exe: &Path, project: Option<&Path>) -> Option<String> {
        let mut cmd = Command::new(exe);
        cmd.current_dir(exe.parent()?)
            .creation_flags(0x08000000)
            .arg("-control")
            .stdin(Stdio::null())
            .stderr(Stdio::null());
        if let Some(project) = project {
            cmd.args(["openWallpaper", "-file"]).arg(project).stdout(Stdio::null());
        } else {
            cmd.arg("getWallpaper").stdout(Stdio::piped());
        }
        let mut worker = cmd.spawn().ok()?;
        if unsafe { WaitForSingleObject(worker.as_raw_handle() as H, 3000) } != 0
            || !worker.wait().ok()?.success()
        {
            return None;
        }
        let mut text = String::new();
        if let Some(stdout) = worker.stdout {
            stdout.take(8192).read_to_string(&mut text).ok()?;
        }
        Some(text.trim().trim_matches('"').replace('/', r"\"))
    }
    pub(super) fn valid(kind: &str, file: &str) -> bool {
        let f = Path::new(file);
        if file.is_empty()
            || file.contains([':', '\0'])
            || !f.components().all(|p| matches!(p, std::path::Component::Normal(_)))
        {
            return false;
        }
        let ext = f.extension().unwrap_or_default().to_string_lossy().to_ascii_lowercase();
        match kind {
            "scene" => matches!(ext.as_str(), "pkg" | "json"),
            "web" => matches!(ext.as_str(), "html" | "htm"),
            "video" => matches!(ext.as_str(), "mp4" | "webm" | "mkv" | "avi" | "mov"),
            _ => false,
        }
    }
    fn playable(dir: &Path) -> Option<PathBuf> {
        let root = dir.canonicalize().ok()?;
        let local = |path: &Path| path.is_file() && path.canonicalize().is_ok_and(|p| p.starts_with(&root));
        let project = dir.join("project.json");
        if !local(&project) {
            return None;
        }
        let mut bytes = Vec::new();
        const LIMIT: usize = 4 * 1024 * 1024;
        fs::File::open(&project).ok()?.take(LIMIT as u64 + 1).read_to_end(&mut bytes).ok()?;
        if bytes.len() > LIMIT {
            return None;
        }
        let info = crate::data::parse(&bytes).ok()?;
        let kind = info.text("type").to_ascii_lowercase();
        let file = info.text("file");
        if !valid(&kind, file) {
            return None;
        }
        (local(&dir.join(file)) || kind == "scene" && local(&dir.join("scene.pkg"))).then_some(project)
    }
    pub(super) fn change(index: usize, cancel: &AtomicBool) -> &'static str {
        let cancelled = || cancel.load(Ordering::Acquire);
        let mut path = active();
        if path.is_none() && !cancelled() {
            let url = wide("steam://rungameid/431960");
            if unsafe { ShellExecuteW(0, 0, url.as_ptr(), 0, 0, 0) } <= 32 {
                return "请启动 Steam 和壁纸引擎";
            }
            for _ in 0..120 {
                if cancelled() {
                    return "已取消";
                }
                std::thread::sleep(Duration::from_secs(1));
                path = active();
                if path.is_some() {
                    std::thread::sleep(Duration::from_millis(1500));
                    break;
                }
            }
        }
        let Some(exe) = path else {
            return "请在 Steam 启动壁纸引擎";
        };
        if cancelled() {
            return "已取消";
        }
        let Some(current) = control(&exe, None) else {
            return "壁纸引擎未响应";
        };
        let Some(install) = exe.parent() else {
            return "安装目录无效";
        };
        let Some(steam) = install.ancestors().nth(2) else {
            return "安装目录无效";
        };
        let mut choices = Vec::new();
        let current = current.to_ascii_lowercase();
        for (base, workshop) in
            [(steam.join("workshop/content/431960"), true), (install.join("projects/myprojects"), false)]
        {
            let Ok(entries) = fs::read_dir(base) else {
                continue;
            };
            for entry in entries.flatten().take(20_000) {
                if !entry.file_type().is_ok_and(|t| t.is_dir()) {
                    continue;
                }
                if workshop && !entry.file_name().to_string_lossy().bytes().all(|b| b.is_ascii_digit()) {
                    continue;
                }
                let dir = entry.path();
                if current.starts_with(&format!(r"{}\", dir.display()).to_ascii_lowercase()) {
                    continue;
                }
                choices.push(dir);
            }
        }
        choices.sort_unstable();
        for offset in 0..choices.len() {
            if cancelled() {
                return "已取消";
            }
            let dir = &choices[(index + offset) % choices.len()];
            if let Some(project) = playable(dir) {
                if cancelled() {
                    return "已取消";
                }
                return if control(&exe, Some(&project)).is_some() {
                    "已更换动态壁纸"
                } else {
                    "壁纸引擎未响应"
                };
            }
        }
        "请先在创意工坊下载壁纸"
    }
}

fn change_wallpaper(folder: String, choice: usize, cancel: &std::sync::atomic::AtomicBool) -> &'static str {
    use std::fs;
    // This path is called only from an explicit click. Never overwrite or
    // rotate the official launcher's wallpaper cache.
    let file = if !folder.is_empty() {
        let Ok(list) = fs::read_dir(folder) else { return "找不到壁纸文件夹" };
        let mut photos: Vec<_> = list
            .flatten()
            .map(|entry| entry.path())
            .filter(|file| {
                matches!(
                    file.extension().unwrap_or_default().to_string_lossy().to_ascii_lowercase().as_str(),
                    "jpg" | "jpeg" | "bmp" | "png"
                ) && file.is_file()
            })
            .take(20000)
            .collect();
        if photos.is_empty() {
            return "文件夹内没有可用图片";
        }
        photos.sort();
        photos[choice % photos.len()].clone()
    } else {
        let Some(local) = std::env::var_os("LOCALAPPDATA") else { return "无法读取本地目录" };
        let out = PathBuf::from(local).join("QigeLauncher").join("PetWallpapers");
        if fs::create_dir_all(&out).is_err() {
            return "无法创建壁纸目录";
        }
        let (_, name, bytes) = WALLS[choice % WALLS.len()];
        let dest = out.join(name);
        if !dest.is_file() && fs::write(&dest, bytes).is_err() {
            return "壁纸保存失败";
        }
        dest
    };
    use std::os::windows::ffi::OsStrExt;
    let path: Vec<_> = file.as_os_str().encode_wide().chain(Some(0)).collect();
    if cancel.load(std::sync::atomic::Ordering::Acquire) {
        return "已取消换壁纸";
    }
    if unsafe { SystemParametersInfoW(0x14, 0, path.as_ptr(), 3) } == 0 {
        "壁纸切换失败"
    } else {
        "已更换桌面壁纸"
    }
}

impl App {
    #[cfg(native_test)]
    pub(super) fn test_pet(&mut self, base: &Path) {
        assert!(self.testing);
        wallpaper::check(base);
        assert!(engine::valid("video", "content/movie.webm"));
        assert!(engine::valid("scene", "scene.pkg"));
        assert!(!engine::valid("scene", "../outside.json"));
        assert!(!engine::valid("web", "https://example.org/page.html"));
        assert!(!engine::valid("video", "program.exe"));
        let mut data=b"GIF89a\x01\0\x01\0\x80\0\0\0\0\0\xff\xff\xff!\xf9\x04\x01\x05\0\0\0,\0\0\0\0\x01\0\x01\0\0\x02\x02D\x01\0".to_vec();
        data.extend_from_within(19..);
        data.push(b';');
        let encoded = encode(&data);
        assert_eq!(decode(&encoded).as_deref(), Some(data.as_slice()));
        assert!(decode("YQ=A").is_none());
        assert_eq!(gif_delays(&data), Some(vec![Duration::from_millis(50); 2]));
        for n in 0..data.len() {
            assert!(gif_delays(&data[..n]).is_none());
        }
        let mut large = data.clone();
        large[7] = 3;
        assert!(gif_delays(&large).is_none());
        let mut excessive = data[..19].to_vec();
        for _ in 0..121 {
            excessive.extend_from_slice(&data[19..42]);
        }
        excessive.push(b';');
        assert!(gif_delays(&excessive).is_none());
        let old = self.root.clone();
        let page = self.page;
        let count = self.root.apps().len();
        self.settings(2);
        let gif = base.join("pet-drop.GIF");
        std::fs::write(&gif, &data).unwrap();
        assert!(self.drop_pet_gif(std::slice::from_ref(&gif)));
        assert_eq!(self.root.cfg().num("IslandMascot", 0), 5);
        assert_eq!(self.root.apps().len(), count);
        let saved = self.root.cfg().get("IslandMascotGif").clone();
        std::fs::write(&gif, b"not a GIF").unwrap();
        assert!(self.drop_pet_gif(std::slice::from_ref(&gif)));
        assert_eq!(self.root.cfg().get("IslandMascotGif"), &saved);
        self.pet.sync(self.root.cfg(), false, true);
        self.paint(PREFS);
        assert!(matches!(*self.pet.preview.borrow(), Some(Preview::Bitmap(..))));
        self.status.clear();
        self.settings(page);
        self.root = old.clone();
        let mut sample = Value::default();
        sample.set("RustOnlineWallpaper", true);
        assert_eq!(wall_source(&sample), 18);
        let cancel = std::sync::Arc::new(std::sync::atomic::AtomicBool::new(false));
        let mut pending = Pet::default();
        pending.changing = Some(WallJob { source: 18, cancel: cancel.clone() });
        sample.set("DisablePetWallpaper", true);
        pending.sync(&sample, false, false);
        assert!(cancel.load(std::sync::atomic::Ordering::Acquire));
        let was_expanded = self.expanded;
        for header in [rect(12, 0, 420, 48), rect(0, 171, 260, 48), rect(23, 190, 420, 48)] {
            let travel = header.w() - 75;
            let left = Pet::handle(header, true, 0);
            let right = Pet::handle(header, false, 0);
            assert_eq!(left.1.x, header.x + 8);
            assert_eq!(right.1.right, header.right - 8);
            assert_eq!(right.1.y, header.y + 4);
            assert_eq!(Pet::handle(header, true, travel), right);
            assert_eq!(Pet::handle(header, false, -travel), left);
        }
        let old_screen = rect(-1020, 550, 74, 50);
        let local = Pet::local_sticky(old_screen, rect(-1150, 425, 555, 278), 1.25);
        assert_eq!(local, rect(104, 100, 59, 40));
        let mut hits = vec![(local, A::Pet(0)), (local, A::Widget(2))];
        pending.sticky = Some((0, old_screen));
        pending.retain_hit(&mut hits, Point { x: 114, y: 111 });
        assert_eq!(hits.last().unwrap().1, A::Pet(0));
        self.expanded = true;
        self.root.options().set("RustPet", false);
        self.root.options().set("HideIsland", false);
        self.root.options().set("IslandAlwaysVisible", false);
        self.root.options().set("IslandMascotGif", encoded);
        self.island_todos();
        for id in 0..7 {
            self.root.options().set("IslandMascot", id);
            self.layout();
            self.paint(ISLAND);
            if id == 5 {
                let draft = self.root.clone();
                let (Value::Image(a), Value::Image(b)) =
                    (self.root.cfg().get("IslandMascotGif"), draft.cfg().get("IslandMascotGif"))
                else {
                    panic!("GIF must share its backing buffer");
                };
                assert!(std::sync::Arc::ptr_eq(a, b));
            }
            let hits = &self.hits[ISLAND];
            assert!(hits.iter().any(|(_, a)| matches!(a, A::Inbox(_))));
            for item in [A::Pet(0), A::Phone(0), A::NewTodo, A::Widget(2), A::Media(0)] {
                assert!(hits.iter().any(|(_, a)| *a == item), "missing {item:?} for mascot {id}");
            }
            self.pet.sync(self.root.cfg(), true, true);
            assert_eq!(self.pet.interval(), Some(50));
            assert!(self.pet.tick(Instant::now() + Duration::from_millis(60)));
            if id == 5 {
                assert_eq!(self.pet.gif.as_ref().unwrap().frame, 1);
            } else {
                assert_ne!(self.pet.art.as_ref().unwrap().matrix, 0);
            }
            self.pet.epoch = Some(Instant::now() - Duration::from_millis(1250));
            self.pet.sync(self.root.cfg(), false, true);
            let played = self.pet.elapsed;
            assert!(played >= Duration::from_millis(1250));
            assert!(self.pet.interval().is_none() && self.pet.art.is_none() && self.pet.gif.is_none());
            self.pet.sync(self.root.cfg(), true, false);
            assert!(self.pet.interval().is_none() && self.pet.epoch.is_none());
            assert_eq!(self.pet.elapsed, played);
            self.pet.sync(self.root.cfg(), true, true);
            assert!(self.pet.interval().is_some());
            if id == 5 {
                assert_eq!(self.pet.gif.as_ref().unwrap().frame, 1);
            } else {
                assert!(self.pet.art.is_some());
            }
        }
        let b = self.hits[ISLAND].iter().find(|(_, a)| *a == A::Pet(0)).unwrap().0;
        self.pet_event(ISLAND, 0x201, Point { x: b.x + 25, y: b.y + 16 });
        self.pet_event(ISLAND, 0x200, Point { x: 25, y: b.y + 16 });
        assert!(self.pet.shift < 0);
        self.pet_event(ISLAND, 0x202, Point { x: 25, y: b.y + 16 });
        assert!(self.root.cfg().flag("IslandAlwaysVisible"));
        self.root.options().set("RustPet", true);
        self.layout();
        check::capture(self, base, PET, "pet");
        assert!(self.hits[PET].iter().any(|(_, a)| *a == A::Pet(0)));
        self.pet.sync(self.root.cfg(), false, true);
        assert!(self.pet.interval().is_none() && self.pet.art.is_none() && self.pet.gif.is_none());
        self.root = old;
        self.reset_widget();
        self.expanded = was_expanded;
        self.layout();
    }
    pub(super) fn pet_preview(&self, c: &Canvas, b: Rect) {
        if self.pet.art.is_some() || self.pet.gif.is_some() {
            self.pet.draw(c, b);
        } else {
            // A collapsed island releases its paths and stops ticking. The
            // settings preview is static and only loaded on its own tab.
            let mut cache = self.pet.preview.borrow_mut();
            match cache.get_or_insert_with(|| {
                let cfg = self.root.cfg();
                let id = cfg.num("IslandMascot", 0).clamp(0, 6) as usize;
                if id == 5 {
                    if let Value::Image(bytes) = cfg.get("IslandMascotGif") {
                        if let Some(gif) = Gif::load(bytes) {
                            let due = Instant::now() + gif.delays[0];
                            return Preview::Bitmap(gif, due);
                        }
                    }
                }
                Preview::Vector(Art::new(if id == 5 { 0 } else { id }))
            }) {
                Preview::Vector(art) => art.paint(c, b, 0.),
                Preview::Bitmap(gif, _) => c.picture(b, &gif.picture, 1),
            }
        }
    }
    pub(crate) fn pet_preview_visible(&self) -> bool {
        self.backup.is_some() && self.page == 2 && self.sections.y < 312 && visible(self.windows[PREFS])
    }
    pub(super) fn pet_preview_delay(&self) -> Option<u32> {
        if self.animation.reduced || !self.pet_preview_visible() {
            return None;
        }
        if let Some(Preview::Bitmap(gif, _)) = self.pet.preview.borrow().as_ref() {
            if gif.delays.len() > 1 {
                return Some(gif.delays[gif.frame].as_millis().max(10) as u32);
            }
        }
        None
    }
    pub(super) fn pet_preview_tick(&mut self, now: Instant) {
        if !self.pet_preview_visible() || self.animation.reduced {
            return;
        }
        if let Some(Preview::Bitmap(gif, next)) = self.pet.preview.get_mut() {
            if now >= *next && gif.delays.len() > 1 {
                gif.next();
                *next = now + gif.delays[gif.frame];
                redraw(self.windows[PREFS]);
            }
        }
    }
    pub(super) fn discard_pet_preview(&mut self) {
        self.pet.preview.get_mut().take();
    }
    fn set_pet_gif(&mut self, path: &Path) -> bool {
        use std::io::Read;
        let mut data = Vec::new();
        let valid =
            std::fs::File::open(path).and_then(|f| f.take(MAX_GIF as u64 + 1).read_to_end(&mut data)).is_ok()
                && Gif::load(&data).is_some();
        if !valid {
            return false;
        }
        self.root.options().set("IslandMascotGif", Value::Image(data.into()));
        self.root.options().set("IslandMascot", 5);
        self.pet.selected = None;
        true
    }
    pub(super) fn drop_pet_gif(&mut self, paths: &[PathBuf]) -> bool {
        if self.page != 2
            || self.backup.is_none()
            || !paths.iter().any(|p| p.extension().is_some_and(|e| e.eq_ignore_ascii_case("gif")))
        {
            return false;
        }
        if self.prompt != A::None {
            return true;
        }
        if paths.len() == 1 && self.set_pet_gif(&paths[0]) {
            self.status.clear();
            self.jump_setting(1);
            self.layout();
        } else {
            self.status = "请选择一个有效的 GIF，最大 2 MB、512 × 512、120 帧。".into();
        }
        redraw(self.windows[PREFS]);
        true
    }
    pub(super) fn pet_name(&self) -> &'static str {
        NAMES.get(self.root.cfg().num("IslandMascot", 0) as usize).copied().unwrap_or(NAMES[0])
    }
    pub(super) fn pet_sync(&mut self, animate: bool) {
        self.pet.preview.get_mut().take();
        // The legacy profile represents a GIF as a Base64 string. Keep
        // its original wire format with the profile writer's binary field
        // and share the bytes between live settings and the Cancel draft.
        if let encoded @ (Value::Text(_) | Value::Short(..)) = self.root.cfg().get("IslandMascotGif") {
            if let Some(bytes) = decode(encoded.string()) {
                self.root.options().set("IslandMascotGif", Value::Image(bytes.into()));
            }
        }
        let cfg = self.root.cfg();
        let detached = cfg.flag("RustPet");
        let h = self.windows[PET];
        if detached {
            let bounds = workarea();
            let (w, hg) = (scale(176, self.dpi), scale(90, self.dpi));
            let x =
                cfg.num("RustPetX", bounds.right - w - 32).clamp(bounds.x, (bounds.right - w).max(bounds.x));
            let y = cfg
                .num("RustPetY", bounds.bottom - hg - 126)
                .clamp(bounds.y, (bounds.bottom - hg).max(bounds.y));
            if !visible(h) {
                unsafe {
                    SetWindowLongW(h, -20, GetWindowLongW(h, -20) | 0x80000);
                }
            }
            position(h, rect(x, y, w, hg), 1, true);
            if !visible(h) {
                show(h, false);
            } else {
                redraw(h);
            }
        } else if visible(h) {
            hide(h);
        }
        let active = detached || !self.island_parked();
        self.pet.sync(cfg, active, animate);
    }
    pub(super) fn pet_view(&mut self, c: &Canvas, hits: &mut Hits) {
        let b = rect(0, 0, c.w, c.h);
        self.pet.draw(c, b);
        hits.push((b, A::Pet(0)));
        if let Some((s, _)) = self.pet.popup {
            c.fill(rect(2, 2, c.w - 4, 21), 10, 0x101b2e);
            c.center(rect(2, 2, c.w - 4, 21), s, 12, 0xe1ebff);
        }
    }
    pub(super) fn pet_action(&mut self, id: usize) {
        if id == 2 {
            self.motion_menu();
            return;
        }
        let cfg = self.root.cfg();
        let detached = cfg.flag("RustPet");
        let owner = self.windows[if self.backup.is_some() {
            PREFS
        } else if detached {
            PET
        } else {
            ISLAND
        }];
        let choice = if id == 1 {
            if self.testing {
                return;
            }
            let mut opts: Vec<_> = NAMES
                .iter()
                .enumerate()
                .map(|(i, &s)| {
                    let mark = if self.pet_name() == s { "✓  " } else { "" };
                    (10 + i as u32, format!("{mark}{s}"))
                })
                .collect();
            opts.extend([
                (0, String::new()),
                (3, "导入自定义 GIF…".into()),
                (4, if detached { "放回灵动岛" } else { "移到桌面" }.into()),
                (5, if cfg.flag("IslandAlwaysVisible") { "贴边隐藏" } else { "始终显示灵动岛" }.into()),
                (
                    6,
                    if cfg.flag("DisablePetWallpaper") {
                        "开启单击换壁纸"
                    } else {
                        "关闭单击换壁纸"
                    }
                    .into(),
                ),
                (7, format!("{}选择本地壁纸文件夹…", if wall_source(cfg) == 7 { "✓  " } else { "" })),
                (8, format!("{}使用内置壁纸", if wall_source(cfg) == 8 { "✓  " } else { "" })),
                (18, format!("{}使用哲风在线壁纸", if wall_source(cfg) == 18 { "✓  " } else { "" })),
                (
                    17,
                    format!(
                        "{}使用 Wallpaper Engine",
                        if cfg.flag("UseWallpaperEngine") { "✓  " } else { "" }
                    ),
                ),
                (9, "灵动岛设置".into()),
            ]);
            if self.pet.wallpaper.is_some() {
                opts.push((19, "取消换壁纸".into()));
            }
            match menu(owner, &opts) {
                0 => return,
                cmd => cmd,
            }
        } else {
            id as u32
        };
        match choice {
            0 => {
                if self.testing || self.pet.wallpaper.is_some() {
                    return;
                }
                if cfg.flag("DisablePetWallpaper") {
                    self.pet.feedback("右键可设置桌宠");
                } else {
                    let source = wall_source(cfg);
                    let base = self.store.directory().to_owned();
                    let folder = cfg.text("RustWallpaperFolder").to_string();
                    let next = cfg.num("RustWallpaperIndex", 0).max(0);
                    if source != 18 {
                        self.root.options().set("RustWallpaperIndex", next.saturating_add(1));
                    }
                    let (tx, rx) = std::sync::mpsc::channel();
                    self.pet.wallpaper = Some(rx);
                    self.pet.feedback(if source == 18 {
                        "正在获取哲风原图…"
                    } else {
                        "正在更换壁纸…"
                    });
                    let cancel = std::sync::Arc::new(std::sync::atomic::AtomicBool::new(false));
                    self.pet.changing = Some(WallJob { source, cancel: cancel.clone() });
                    std::thread::spawn(move || {
                        let message = match source {
                            17 => engine::change(next as usize, &cancel),
                            18 => wallpaper::change(&base, &cancel),
                            _ => change_wallpaper(folder, next as usize, &cancel),
                        };
                        let _ = tx.send(message);
                    });
                }
            }
            3 | 15 => {
                if self.testing {
                    return;
                }
                let Some(path) = select_gif(owner) else {
                    return;
                };
                if !self.set_pet_gif(Path::new(&path)) {
                    tip(owner, "请选择有效的 GIF，最大 2 MB、512 × 512、120 帧。");
                    return;
                }
            }
            4 => self.root.options().set("RustPet", !detached),
            5 | 6 => {
                let key = if choice == 5 { "IslandAlwaysVisible" } else { "DisablePetWallpaper" };
                let enabled = !cfg.flag(key);
                self.root.options().set(key, enabled);
            }
            7 | 8 | 18 => {
                let folder = if choice == 7 {
                    if self.testing {
                        return;
                    }
                    let Some(path) = folder(owner) else {
                        return;
                    };
                    path
                } else {
                    String::new()
                };
                if choice == 7 {
                    self.pet.changing = None;
                    self.pet.wallpaper = None;
                }
                self.root.options().set("RustWallpaperFolder", folder);
                self.root.options().set("RustOnlineWallpaper", choice == 18);
                self.root.options().set("UseWallpaperEngine", false);
                self.root.options().set("DisablePetWallpaper", false);
            }
            9 => {
                self.settings(2);
                return;
            }
            17 => {
                self.root.options().set("UseWallpaperEngine", true);
                self.root.options().set("RustOnlineWallpaper", false);
                self.root.options().set("DisablePetWallpaper", false);
            }
            19 => {
                self.pet.changing = None;
                self.pet.wallpaper = None;
                self.pet.feedback("已取消换壁纸");
            }
            10..=16 => self.root.options().set("IslandMascot", choice as i32 - 10),
            _ => return,
        }
        if self.backup.is_none() && choice != 19 && !(choice == 0 && wall_source(self.root.cfg()) == 18) {
            self.persist();
        }
        self.layout();
    }
    pub(super) fn pet_event(&mut self, i: usize, id: u32, p: Point) {
        if i != PET && i != ISLAND {
            return;
        }
        let h = self.windows[i];
        let area = bounds(h);
        let point = Point { x: area.x + scale(p.x, self.dpi), y: area.y + scale(p.y, self.dpi) };
        let pet = self.hit(i, p) == A::Pet(0);
        if id == 0x215 {
            self.pet.dragging = None;
            self.pet.shift = 0;
            self.pet.sticky = None;
            redraw(h);
            return;
        }
        if id == 0x201 && pet {
            self.pet.dragging = Some(Drag { surface: i, start: point, origin: area, moved: false });
            self.pet.hint_since = None;
            self.pet.popup = None;
            return;
        }
        if id == 0x2a3 || (id == 0x200 && !pet) {
            self.pet.sticky = None;
            self.pet.hint_since = None;
            if self.pet.popup.is_some_and(|(text, _)| text == "左拖常驻，右拖贴边") {
                self.pet.popup = None;
                redraw(h);
            }
        }
        if id == 0x200 && pet && self.pet.dragging.is_none() {
            if !self.expanded && i == ISLAND {
                // Preserve the original physical target under the pointer.
                // It may move on both axes, especially on a vertical edge.
                self.pet.sticky =
                    self.hits[i].iter().rev().find(|(r, a)| *a == A::Pet(0) && r.inside(p)).map(|(r, _)| {
                        let b = r.scaled(self.dpi);
                        (h, rect(area.x + b.x, area.y + b.y, b.w(), b.h()))
                    });
            } else if self.pet.sticky.is_some_and(|(_, r)| !r.inside(point)) {
                self.pet.sticky = None;
            }
            if i == ISLAND && self.hover[i] != A::Pet(0) {
                self.pet.hint_since = Some(Instant::now());
            }
        }
        if !matches!(id, 0x200 | 0x202) {
            return;
        }
        let Some(drag) = &mut self.pet.dragging else {
            return;
        };
        if i != drag.surface {
            return;
        }
        let (dx, dy) = (point.x - drag.start.x, point.y - drag.start.y);
        if dx.abs().max(dy.abs()) >= scale(4, self.dpi) {
            drag.moved = true;
        }
        if drag.moved {
            self.last_inside = Instant::now();
            if i == PET {
                let desktop = workarea();
                let x = (drag.origin.x + dx).clamp(desktop.x, (desktop.right - area.w()).max(desktop.x));
                let y = (drag.origin.y + dy).clamp(desktop.y, (desktop.bottom - area.h()).max(desktop.y));
                if !self.testing {
                    unsafe {
                        SetWindowPos(h, 0, x, y, 0, 0, 0x15);
                    }
                }
                if id == 0x202 {
                    self.root.options().set("RustPetX", x);
                    self.root.options().set("RustPetY", y);
                }
            } else {
                let range = self.pet.travel.get().max(1);
                self.pet.sticky = None;
                let left = self.root.cfg().flag("IslandAlwaysVisible");
                let sign = if left { 1 } else { -1 };
                self.pet.shift = (scale(dx, 1. / self.dpi) * sign).clamp(0, range) * sign;
                if id == 0x202 && self.pet.shift.abs() * 2 >= range {
                    self.root.options().set("IslandAlwaysVisible", !left);
                }
                redraw(h);
            }
        }
        if id == 0x202 {
            let moved = drag.moved;
            self.pet.shift = 0;
            self.pet.dragging = None;
            if moved {
                self.drag = None;
                if self.backup.is_none() && !self.testing {
                    self.persist();
                }
                self.layout();
            }
        }
    }
}
