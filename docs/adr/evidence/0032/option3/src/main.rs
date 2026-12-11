// Option 3: the interpolation pipeline in Rust over ncnn's C API, with rife.Warp registered through
// the C API's custom-layer hooks (CPU only: the C API has no Vulkan blob type). The warp samples as
// rife-ncnn-vulkan's rife.Warp does (MIT, Copyright (c) 2020 nihui).
#[path = "../../frames.rs"]
mod frames;
use std::ffi::CString;
use std::os::raw::{c_char, c_float, c_int, c_uchar, c_void};

type Mat = *mut c_void;
type Opt = *mut c_void;
type Net = *mut NetT;
type Ex = *mut c_void;
#[repr(C)]
struct NetT { pthis: *mut c_void, factory: *mut c_void }
#[repr(C)]
struct LayerT {
    pthis: *mut c_void,
    load_param: *const c_void,
    load_model: *const c_void,
    create_pipeline: *const c_void,
    destroy_pipeline: *const c_void,
    forward_1: *const c_void,
    forward_n: extern "C" fn(*const LayerT, *const Mat, c_int, *mut Mat, c_int, Opt) -> c_int,
    forward_inplace_1: *const c_void,
    forward_inplace_n: *const c_void,
}
extern "C" {
    fn ncnn_net_create() -> Net;
    fn ncnn_net_destroy(n: Net);
    fn ncnn_net_get_option(n: Net) -> Opt;
    fn ncnn_option_set_num_threads(o: Opt, v: c_int);
    fn ncnn_option_get_num_threads(o: Opt) -> c_int;
    fn ncnn_option_set_use_vulkan_compute(o: Opt, v: c_int);
    fn ncnn_option_set_use_fp16_packed(o: Opt, v: c_int);
    fn ncnn_option_set_use_fp16_storage(o: Opt, v: c_int);
    fn ncnn_option_set_use_fp16_arithmetic(o: Opt, v: c_int);
    fn ncnn_option_set_use_bf16_storage(o: Opt, v: c_int);
    fn ncnn_net_register_custom_layer_by_type(n: Net, t: *const c_char, c: extern "C" fn(*mut c_void) -> *mut LayerT, d: extern "C" fn(*mut LayerT, *mut c_void), u: *mut c_void);
    fn ncnn_net_load_param(n: Net, p: *const c_char) -> c_int;
    fn ncnn_net_load_model(n: Net, p: *const c_char) -> c_int;
    fn ncnn_layer_create() -> *mut LayerT;
    fn ncnn_layer_destroy(l: *mut LayerT);
    fn ncnn_layer_set_one_blob_only(l: *mut LayerT, v: c_int);
    fn ncnn_layer_set_support_inplace(l: *mut LayerT, v: c_int);
    fn ncnn_mat_create() -> Mat;
    fn ncnn_mat_create_3d(w: c_int, h: c_int, c: c_int, a: *mut c_void) -> Mat;
    fn ncnn_mat_destroy(m: Mat);
    fn ncnn_mat_fill_float(m: Mat, v: c_float);
    fn ncnn_mat_get_w(m: Mat) -> c_int;
    fn ncnn_mat_get_h(m: Mat) -> c_int;
    fn ncnn_mat_get_c(m: Mat) -> c_int;
    fn ncnn_mat_get_channel_data(m: Mat, c: c_int) -> *mut c_void;
    fn ncnn_mat_from_pixels(p: *const c_uchar, t: c_int, w: c_int, h: c_int, s: c_int, a: *mut c_void) -> Mat;
    fn ncnn_mat_to_pixels(m: Mat, p: *mut c_uchar, t: c_int, s: c_int);
    fn ncnn_mat_substract_mean_normalize(m: Mat, mean: *const c_float, norm: *const c_float);
    fn ncnn_copy_make_border(s: Mat, d: Mat, t: c_int, b: c_int, l: c_int, r: c_int, ty: c_int, v: c_float, o: Opt);
    fn ncnn_copy_cut_border(s: Mat, d: Mat, t: c_int, b: c_int, l: c_int, r: c_int, o: Opt);
    fn ncnn_extractor_create(n: Net) -> Ex;
    fn ncnn_extractor_destroy(e: Ex);
    fn ncnn_extractor_input(e: Ex, name: *const c_char, m: Mat) -> c_int;
    fn ncnn_extractor_extract(e: Ex, name: *const c_char, m: *mut Mat) -> c_int;
}
const PIXEL_RGB: c_int = 1;
const PIXEL_RGBA2RGB: c_int = 4 | (1 << 16);

// rife.Warp: bilinear sampling where the flow points, coordinates clamped, weights from the clamped corner.
extern "C" fn warp_forward(_l: *const LayerT, bottoms: *const Mat, _n: c_int, tops: *mut Mat, _n2: c_int, _o: Opt) -> c_int {
    unsafe {
        let img = *bottoms;
        let flow = *bottoms.add(1);
        let (w, h, c) = (ncnn_mat_get_w(img), ncnn_mat_get_h(img), ncnn_mat_get_c(img));
        let top = ncnn_mat_create_3d(w, h, c, std::ptr::null_mut());
        let (wu, hu) = (w as usize, h as usize);
        let fx = std::slice::from_raw_parts(ncnn_mat_get_channel_data(flow, 0) as *const f32, wu * hu);
        let fy = std::slice::from_raw_parts(ncnn_mat_get_channel_data(flow, 1) as *const f32, wu * hu);
        for q in 0..c {
            let src = std::slice::from_raw_parts(ncnn_mat_get_channel_data(img, q) as *const f32, wu * hu);
            let dst = std::slice::from_raw_parts_mut(ncnn_mat_get_channel_data(top, q) as *mut f32, wu * hu);
            for y in 0..h {
                for x in 0..w {
                    let i = (y * w + x) as usize;
                    let sx = x as f32 + fx[i];
                    let sy = y as f32 + fy[i];
                    let fx0 = sx.floor() as i32;
                    let fy0 = sy.floor() as i32;
                    let x0 = fx0.clamp(0, w - 1);
                    let y0 = fy0.clamp(0, h - 1);
                    let x1 = (fx0 + 1).clamp(0, w - 1);
                    let y1 = (fy0 + 1).clamp(0, h - 1);
                    let a = sx - x0 as f32;
                    let b = sy - y0 as f32;
                    let at = |yy: i32, xx: i32| src[(yy * w + xx) as usize];
                    let t0 = at(y0, x0) * (1.0 - a) + at(y0, x1) * a;
                    let b0 = at(y1, x0) * (1.0 - a) + at(y1, x1) * a;
                    dst[i] = t0 * (1.0 - b) + b0 * b;
                }
            }
        }
        *tops = top;
        0
    }
}
extern "C" fn warp_create(_u: *mut c_void) -> *mut LayerT {
    unsafe {
        let l = ncnn_layer_create();
        (*l).forward_n = warp_forward;
        ncnn_layer_set_one_blob_only(l, 0);
        ncnn_layer_set_support_inplace(l, 0);
        l
    }
}
extern "C" fn warp_destroy(l: *mut LayerT, _u: *mut c_void) { unsafe { ncnn_layer_destroy(l) } }

fn main() {
    let a: Vec<String> = std::env::args().collect();
    let (w, h, f0) = frames::read_ppm(&a[2]);
    let (_, _, f1) = frames::read_ppm(&a[3]);
    let (wi, hi) = (w as c_int, h as c_int);
    let up = |v: c_int| (v + 127) / 128 * 128;
    let (pw, ph) = (up(wi), up(hi));
    unsafe {
        let net = ncnn_net_create();
        let opt = ncnn_net_get_option(net);
        ncnn_option_set_use_vulkan_compute(opt, 0);
        ncnn_option_set_use_fp16_packed(opt, 0);
        ncnn_option_set_use_fp16_storage(opt, 0);
        ncnn_option_set_use_fp16_arithmetic(opt, 0);
        ncnn_option_set_use_bf16_storage(opt, 0);
        ncnn_option_set_num_threads(opt, 4);
        let _ = ncnn_option_get_num_threads(opt);
        let ty = CString::new("rife.Warp").unwrap();
        ncnn_net_register_custom_layer_by_type(net, ty.as_ptr(), warp_create, warp_destroy, std::ptr::null_mut());
        let p = CString::new(format!("{}/flownet.param", a[1])).unwrap();
        let m = CString::new(format!("{}/flownet.bin", a[1])).unwrap();
        assert_eq!(ncnn_net_load_param(net, p.as_ptr()), 0);
        assert_eq!(ncnn_net_load_model(net, m.as_ptr()), 0);
        let unit = [1.0f32 / 255.0; 3];
        let mut ins = Vec::new();
        for f in [&f0, &f1] {
            let src = ncnn_mat_from_pixels(f.as_ptr(), PIXEL_RGBA2RGB, wi, hi, wi * 4, std::ptr::null_mut());
            ncnn_mat_substract_mean_normalize(src, std::ptr::null(), unit.as_ptr());
            let padded = ncnn_mat_create();
            ncnn_copy_make_border(src, padded, 0, ph - hi, 0, pw - wi, 0, 0.0, std::ptr::null_mut());
            ncnn_mat_destroy(src);
            ins.push(padded);
        }
        let time = ncnn_mat_create_3d(pw, ph, 1, std::ptr::null_mut());
        ncnn_mat_fill_float(time, 0.5);
        let ex = ncnn_extractor_create(net);
        for (n, m) in [("in0", ins[0]), ("in1", ins[1]), ("in2", time)] {
            let n = CString::new(n).unwrap();
            assert_eq!(ncnn_extractor_input(ex, n.as_ptr(), m), 0);
        }
        let mut r: Mat = std::ptr::null_mut();
        let o = CString::new("out0").unwrap();
        assert_eq!(ncnn_extractor_extract(ex, o.as_ptr(), &mut r), 0);
        let cut = ncnn_mat_create();
        ncnn_copy_cut_border(r, cut, 0, ncnn_mat_get_h(r) - hi, 0, ncnn_mat_get_w(r) - wi, std::ptr::null_mut());
        let half = [-0.5f32 / 255.0; 3];
        let bytes = [255.0f32; 3];
        ncnn_mat_substract_mean_normalize(cut, half.as_ptr(), bytes.as_ptr());
        let mut rgb = vec![0u8; w * h * 3];
        ncnn_mat_to_pixels(cut, rgb.as_mut_ptr(), PIXEL_RGB, wi * 3);
        for m in [cut, r, time, ins[0], ins[1]] { ncnn_mat_destroy(m); }
        ncnn_extractor_destroy(ex);
        ncnn_net_destroy(net);
        frames::write_ppm(&a[4], w, h, &rgb);
    }
}
