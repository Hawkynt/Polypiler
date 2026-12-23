// Option 3: ncnn's own c_api.h, no shim of ours; the static release library is linked into the crate.
fn main() {
    let dir = std::env::var("NCNN_LIB_DIR").expect("NCNN_LIB_DIR");
    println!("cargo:rustc-link-search=native={}", dir);
    for lib in ["ncnn", "glslang", "SPIRV", "MachineIndependent", "OSDependent", "GenericCodeGen", "glslang-default-resource-limits"] {
        println!("cargo:rustc-link-lib=static={}", lib);
    }
    for lib in ["stdc++", "gomp", "pthread", "dl"] { println!("cargo:rustc-link-lib=dylib={}", lib); }
    println!("cargo:rerun-if-env-changed=NCNN_LIB_DIR");
}
