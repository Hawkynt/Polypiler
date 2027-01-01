# Runs a CP/M .COM test program on kosarev's I8080Machine (or Z80Machine) with BDOS functions 2 and 9 trapped at 0005h.
import sys, time, z80
kind, path = sys.argv[1], sys.argv[2]
m = z80.I8080Machine() if kind == "8080" else z80.Z80Machine()
img = open(path, "rb").read()
mem = bytearray(65536); mem[0x100:0x100+len(img)] = img
mem[0x0000] = 0x76   # HALT at warm boot
mem[0x0005] = 0xC9   # RET at BDOS entry; trapped by breakpoint
m.set_memory_block(0, bytes(mem)); m.pc = 0x100; m.sp = 0xF000
m.set_breakpoint(0x0005)
out = []; t0 = time.time(); ticks = 0
while True:
    before = m.frame_tick
    m.ticks_to_stop = 1_000_000
    ev = m.run()
    if m.pc == 0x0005:
        c = m.c
        if c == 2: out.append(chr(m.e))
        elif c == 9:
            a = m.de
            while m.memory[a] != ord('$'): out.append(chr(m.memory[a])); a += 1
        sys.stdout.write("".join(out)); sys.stdout.flush(); out.clear()
        m.step_over_breakpoint() if hasattr(m, "step_over_breakpoint") else None
    if m.pc in (0x0000, 0x0001):
        break
print(f"\n[{kind} {path}: {time.time()-t0:.1f}s]")
