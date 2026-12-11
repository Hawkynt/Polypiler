// Prototype driver: reads {"image":"hex bytes","at":addr,"e":0|1,"s":sp} as JSON on stdin, calls the routine
// with JSR semantics (return address $FFFF-1 pushed on the stack), runs until the RTS reaches the sentinel or a
// step budget is spent, and prints the final registers, the cycle count and the outcome as JSON.
use m65c816::{Cpu, RamBus};
use serde_json::{json, Value};
use std::io::Read;

fn main() {
    let mut text = String::new();
    std::io::stdin().read_to_string(&mut text).unwrap();
    let v: Value = serde_json::from_str(&text).unwrap();
    let at = v["at"].as_u64().unwrap() as usize;
    let bytes: Vec<u8> = v["image"].as_str().unwrap().split_whitespace().map(|b| u8::from_str_radix(b, 16).unwrap()).collect();
    let mut bus = RamBus::new();
    bus.memory[at..at + bytes.len()].copy_from_slice(&bytes);
    let mut cpu = Cpu::new();
    cpu.regs.e = v["e"].as_u64().unwrap() == 1;
    cpu.regs.p = 0x34;
    cpu.regs.s = v.get("s").and_then(|s| s.as_u64()).unwrap_or(0x01FF) as u16;
    cpu.regs.pbr = (at >> 16) as u8;
    cpu.regs.pc = at as u16;
    // the sentinel return: JSR pushes PC-1 high byte first; RTS returns to $FFFF + 1 = $0000 of the bank
    let sentinel: u16 = 0xFFFE;
    let s = cpu.regs.s as usize;
    bus.memory[s] = (sentinel >> 8) as u8;
    bus.memory[s - 1] = sentinel as u8;
    cpu.regs.s -= 2;
    let start = cpu.cycles;
    let mut outcome = "BudgetExhausted";
    for _ in 0..v.get("steps").and_then(|s| s.as_u64()).unwrap_or(100000) {
        cpu.step(&mut bus);
        if cpu.regs.pc == sentinel.wrapping_add(1) { outcome = "Returned"; break; }
    }
    let r = &cpu.regs;
    println!("{}", json!({"outcome": outcome, "c": r.a, "x": r.x, "y": r.y, "s": r.s, "d": r.d, "dbr": r.dbr, "pbr": r.pbr, "p": r.p, "e": r.e as u8, "cycles": cpu.cycles - start}));
}
