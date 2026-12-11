// Runs SingleStepTests/65816 sample cases through the m65c816 core and prints, per file, the cases that agree.
use m65c816::{Cpu, RamBus};
use serde_json::Value;
use std::time::Instant;

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let dir = &args[1];
    let mut names: Vec<_> = std::fs::read_dir(dir).unwrap().map(|e| e.unwrap().file_name().into_string().unwrap()).collect();
    names.sort();
    let mut bus = RamBus::new();
    let (mut total, mut full, mut cycles) = (0usize, 0usize, 0usize);
    let start = Instant::now();
    for name in names {
        let cases: Value = serde_json::from_str(&std::fs::read_to_string(format!("{dir}/{name}")).unwrap()).unwrap();
        let (mut t, mut f, mut c) = (0, 0, 0);
        let mut first: Option<String> = None;
        for case in cases.as_array().unwrap() {
            let ini = &case["initial"]; let fin = &case["final"];
            let g = |v: &Value, k: &str| v[k].as_u64().unwrap();
            for cell in ini["ram"].as_array().unwrap() { bus.memory[cell[0].as_u64().unwrap() as usize] = cell[1].as_u64().unwrap() as u8; }
            let mut cpu = Cpu::new();
            cpu.regs.pc = g(ini, "pc") as u16; cpu.regs.s = g(ini, "s") as u16; cpu.regs.p = g(ini, "p") as u8;
            cpu.regs.a = g(ini, "a") as u16; cpu.regs.x = g(ini, "x") as u16; cpu.regs.y = g(ini, "y") as u16;
            cpu.regs.dbr = g(ini, "dbr") as u8; cpu.regs.d = g(ini, "d") as u16; cpu.regs.pbr = g(ini, "pbr") as u8;
            cpu.regs.e = g(ini, "e") == 1;
            let n = cpu.step(&mut bus);
            let r = &cpu.regs;
            let mut bad = Vec::new();
            for (k, v) in [("pc", r.pc as u64), ("s", r.s as u64), ("p", r.p as u64), ("a", r.a as u64), ("x", r.x as u64), ("y", r.y as u64), ("dbr", r.dbr as u64), ("d", r.d as u64), ("pbr", r.pbr as u64), ("e", r.e as u64)] {
                if g(fin, k) != v { bad.push(k.to_string()); }
            }
            for cell in fin["ram"].as_array().unwrap() {
                if bus.memory[cell[0].as_u64().unwrap() as usize] as u64 != cell[1].as_u64().unwrap() { bad.push(format!("ram@{:06x}", cell[0].as_u64().unwrap())); }
            }
            t += 1;
            if bad.is_empty() { f += 1 } else if first.is_none() { first = Some(bad.join(",")) }
            if n as usize == case["cycles"].as_array().unwrap().len() { c += 1 }
            for cell in fin["ram"].as_array().unwrap() { bus.memory[cell[0].as_u64().unwrap() as usize] = 0; }
            for cell in ini["ram"].as_array().unwrap() { bus.memory[cell[0].as_u64().unwrap() as usize] = 0; }
        }
        println!("{name} {t} {f} {c} {}", first.unwrap_or_default());
        total += t; full += f; cycles += c;
    }
    let el = start.elapsed().as_secs_f64();
    eprintln!("cases {total} full {full} cycles {cycles} wall {el:.2}s per100 {:.3}ms", 100.0 * el / total as f64 * 1000.0);
}
