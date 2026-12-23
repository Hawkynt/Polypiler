// Links the C shim of option 1 or 2 dynamically: PLY_SHIM_DIR names the folder of libply_ncnn.so.
fn main() {
    let dir = std::env::var("PLY_SHIM_DIR").expect("PLY_SHIM_DIR");
    println!("cargo:rustc-link-search=native={}", dir);
    println!("cargo:rustc-link-lib=dylib=ply_ncnn");
    println!("cargo:rustc-link-arg=-Wl,-rpath,{}", dir);
    println!("cargo:rerun-if-env-changed=PLY_SHIM_DIR");
}
