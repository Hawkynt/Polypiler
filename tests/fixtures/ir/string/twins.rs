// The Rust twin of the encoded strings of #379: a UTF-8 `str` and its byte indices, its `chars`, its
// slicing (which fails on a cut that is no char boundary), its ordering, `String::from_utf8` and
// `String::from_utf8_lossy`. One line per outcome; rust.expected is what rustc's build printed.
// Byte strings are written in upper-case hexadecimal without separators, "-" for the empty one.

fn hex(bytes: &[u8]) -> String {
    if bytes.is_empty() {
        return "-".to_string();
    }
    bytes.iter().map(|b| format!("{:02X}", b)).collect()
}

fn sign(ordering: std::cmp::Ordering) -> i32 {
    match ordering {
        std::cmp::Ordering::Less => -1,
        std::cmp::Ordering::Equal => 0,
        std::cmp::Ordering::Greater => 1,
    }
}

fn main() {
    let texts = [
        "", "a", "ab", "abc", "n\u{E9}", "\u{1F600}", "a\u{1F600}b", "\u{FF5E}", "\u{7F}\u{80}", "\u{7FF}",
        "\u{800}", "\u{FFFF}", "\u{10000}", "\u{10FFFF}",
    ];
    let malformed: [&[u8]; 13] = [
        &[0x6E, 0xC3, 0x28], &[0xC3, 0x28], &[0xC0, 0x80], &[0xE0, 0x80, 0x80], &[0xED, 0xA0, 0x80],
        &[0xF4, 0x90, 0x80, 0x80], &[0xF0, 0x9F, 0x98], &[0x80], &[0xFF], &[0xE1, 0x80], &[0xF5, 0x80],
        &[0x61, 0xF1, 0x80, 0x80, 0xE1, 0x80, 0xC2, 0x62, 0x80, 0x63, 0x80, 0xBF, 0x64],
        &[0xF0, 0x9F, 0x98, 0x80],
    ];

    for text in texts.iter() {
        let h = hex(text.as_bytes());
        println!("len codeunit {} {}", h, text.len());
        println!("len scalar {} {}", h, text.chars().count());
        for (index, byte) in text.as_bytes().iter().enumerate() {
            println!("at codeunit {} {} {:X}", h, index, byte);
        }
        for (index, scalar) in text.chars().enumerate() {
            println!("at scalar {} {} {:X}", h, index, scalar as u32);
        }
        for start in 0..=text.len() {
            for length in 0..=text.len() - start {
                match text.get(start..start + length) {
                    Some(slice) => println!("slice {} {} {} ok {}", h, start, length, hex(slice.as_bytes())),
                    None => println!("slice {} {} {} trap", h, start, length),
                }
            }
        }
        for other in texts.iter() {
            let o = hex(other.as_bytes());
            println!("cmp {} {} {}", h, o, sign(text.cmp(other)));
            println!("eq {} {} {}", h, o, text == other);
            println!("concat {} {} {}", h, o, hex(format!("{}{}", text, other).as_bytes()));
        }
    }

    for bytes in malformed.iter() {
        let h = hex(bytes);
        match String::from_utf8(bytes.to_vec()) {
            Ok(_) => println!("validate {} ok", h),
            Err(_) => println!("validate {} trap", h),
        }
        println!("lossy {} {}", h, hex(String::from_utf8_lossy(bytes).as_bytes()));
    }
}
