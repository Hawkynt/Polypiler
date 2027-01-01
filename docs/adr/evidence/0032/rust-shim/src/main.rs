// Drives a C shim (options 1 and 2): one in-between of a frame pair at t = 0.5.
#[path = "../../frames.rs"]
mod frames;
use std::ffi::CString;
use std::os::raw::{c_char, c_float, c_int, c_uchar, c_void};
extern "C" {
    fn ply_ncnn_gpu_ready() -> c_int;
    fn ply_ncnn_open_rife(dir: *const c_char, gpu: c_int) -> *mut c_void;
    fn ply_ncnn_between(it: *mut c_void, a: *const c_uchar, b: *const c_uchar, w: c_int, h: c_int, t: c_float, rgb: *mut c_uchar) -> c_int;
    fn ply_ncnn_close(it: *mut c_void);
}
fn main() {
    let a: Vec<String> = std::env::args().collect();
    let (w, h, f0) = frames::read_ppm(&a[2]);
    let (_, _, f1) = frames::read_ppm(&a[3]);
    let gpu = a.get(5).map(|s| s == "gpu").unwrap_or(false);
    unsafe {
        if gpu { println!("gpu ready: {}", ply_ncnn_gpu_ready()); }
        let dir = CString::new(a[1].as_str()).unwrap();
        let it = ply_ncnn_open_rife(dir.as_ptr(), gpu as c_int);
        assert!(!it.is_null(), "model did not load");
        let mut rgb = vec![0u8; w * h * 3];
        let r = ply_ncnn_between(it, f0.as_ptr(), f1.as_ptr(), w as c_int, h as c_int, 0.5, rgb.as_mut_ptr());
        assert_eq!(r, 0, "between failed");
        ply_ncnn_close(it);
        frames::write_ppm(&a[4], w, h, &rgb);
    }
}
