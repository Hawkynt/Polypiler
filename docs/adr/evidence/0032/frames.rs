// PPM (P6) in, RGBA for the interpolator, PPM out: shared by the prototypes' drivers.
pub fn read_ppm(path: &str) -> (usize, usize, Vec<u8>) {
    let data = std::fs::read(path).expect("frame");
    let mut fields = Vec::new();
    let mut i = 0;
    while fields.len() < 4 {
        while data[i].is_ascii_whitespace() { i += 1; }
        let s = i;
        while !data[i].is_ascii_whitespace() { i += 1; }
        fields.push(String::from_utf8_lossy(&data[s..i]).to_string());
    }
    i += 1;
    assert_eq!(fields[0], "P6");
    let w: usize = fields[1].parse().unwrap();
    let h: usize = fields[2].parse().unwrap();
    let rgb = &data[i..i + w * h * 3];
    let mut rgba = Vec::with_capacity(w * h * 4);
    for p in rgb.chunks(3) { rgba.extend_from_slice(&[p[0], p[1], p[2], 255]); }
    (w, h, rgba)
}
pub fn write_ppm(path: &str, w: usize, h: usize, rgb: &[u8]) {
    let mut out = format!("P6\n{} {}\n255\n", w, h).into_bytes();
    out.extend_from_slice(rgb);
    std::fs::write(path, out).expect("write");
}
