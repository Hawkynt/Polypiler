// The UTF-8 validation measurement of #379: 100 000 byte strings from SplitMix64 with the seed 172,
// each checked by String::from_utf8 and replaced by String::from_utf8_lossy. Half of the strings are
// bytes drawn from the boundaries of Table 3-7 (and now and then any byte), half are the UTF-8 of
// random scalars, every third of them with one byte overwritten. A line per string,
// "<bytes> <ok|trap> <lossy bytes>" in upper-case hexadecimal ("-" for none); the last line is
// "<count> <valid> <FNV-1a 64 of every line before it, each with its newline>". fuzz.expected holds
// that last line; with the argument --lines every line is printed.

const INTERESTING: [u8; 25] = [
    0x00, 0x41, 0x7F, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC0, 0xC1, 0xC2, 0xDF, 0xE0, 0xE1, 0xEC, 0xED, 0xEE,
    0xEF, 0xF0, 0xF1, 0xF3, 0xF4, 0xF5, 0xFF,
];

struct SplitMix64(u64);

impl SplitMix64 {
    fn next(&mut self) -> u64 {
        self.0 = self.0.wrapping_add(0x9E37_79B9_7F4A_7C15);
        let mut z = self.0;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^ (z >> 31)
    }
}

fn hex(bytes: &[u8]) -> String {
    if bytes.is_empty() {
        return "-".to_string();
    }
    bytes.iter().map(|b| format!("{:02X}", b)).collect()
}

fn scalar(random: &mut SplitMix64) -> char {
    let r = random.next();
    let value = match r % 4 {
        0 => (r >> 8) % 0x80,
        1 => 0x80 + (r >> 8) % 0x780,
        2 => {
            let v = 0x800 + (r >> 8) % 0xF800;
            if (0xD800..0xE000).contains(&v) { v + 0x800 } else { v }
        }
        _ => 0x10000 + (r >> 8) % 0x100000,
    };
    char::from_u32(value as u32).unwrap()
}

fn generate(random: &mut SplitMix64) -> Vec<u8> {
    if random.next() % 2 == 0 {
        let length = random.next() % 13;
        (0..length)
            .map(|_| {
                let r = random.next();
                if r % 4 == 0 { ((r >> 8) & 0xFF) as u8 } else { INTERESTING[((r >> 8) % 25) as usize] }
            })
            .collect()
    } else {
        let count = random.next() % 5;
        let mut bytes = Vec::new();
        for _ in 0..count {
            let mut buffer = [0u8; 4];
            bytes.extend_from_slice(scalar(random).encode_utf8(&mut buffer).as_bytes());
        }
        let r = random.next();
        if r % 3 == 0 && !bytes.is_empty() {
            let at = ((r >> 8) % bytes.len() as u64) as usize;
            bytes[at] = INTERESTING[((r >> 32) % 25) as usize];
        }
        bytes
    }
}

fn main() {
    let lines = std::env::args().any(|argument| argument == "--lines");
    let mut random = SplitMix64(172);
    let mut hash: u64 = 0xCBF2_9CE4_8422_2325;
    let mut valid = 0;
    for _ in 0..100_000 {
        let bytes = generate(&mut random);
        let ok = String::from_utf8(bytes.clone()).is_ok();
        if ok {
            valid += 1;
        }
        let line = format!("{} {} {}\n", hex(&bytes), if ok { "ok" } else { "trap" }, hex(String::from_utf8_lossy(&bytes).as_bytes()));
        for byte in line.bytes() {
            hash = (hash ^ byte as u64).wrapping_mul(0x0000_0100_0000_01B3);
        }
        if lines {
            print!("{}", line);
        }
    }
    println!("100000 {} {:016X}", valid, hash);
}
