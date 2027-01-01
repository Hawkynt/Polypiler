# Prototype driver: runs a Z80 or 8080 routine from a JSON initial state given on standard input
# ({"cpu":"z80"|"8080","image":"hex","at":addr,"regs":{...},"ports":[[port,value],...]}), calls it with a
# return address pushed as CALL does, stops when RET reaches that address, and prints the final state,
# the port accesses and the T-states as JSON.
import json, sys, z80
v = json.load(sys.stdin)
m = z80.I8080Machine() if v["cpu"] == "8080" else z80.Z80Machine()
mem = bytearray(65536); at = v["at"]; image = bytes.fromhex(v["image"])
mem[at:at + len(image)] = image
for addr, data in v.get("memory", {}).items():
    block = bytes.fromhex(data); a = int(addr, 0); mem[a:a + len(block)] = block
sentinel = 0xFFFF
sp = v.get("regs", {}).get("sp", 0xF000)
mem[sp - 2] = sentinel & 0xFF; mem[sp - 1] = sentinel >> 8
m.set_memory_block(0, bytes(mem))
for k, val in v.get("regs", {}).items(): setattr(m, k, val)
m.sp = sp - 2; m.pc = at
inputs = list(v.get("ports", [])); events = []
unscripted = []
def inp(port):
    if not inputs:
        unscripted.append(port); return 0xFF
    value = inputs.pop(0)[1]
    events.append(["r", port, value]); return value
def out(port, value): events.append(["w", port, value])
m.set_input_callback(inp); m.set_output_callback(out)
start = m.frame_tick; outcome = "BudgetExceeded"
for _ in range(v.get("steps", 100000)):
    m.ticks_to_stop = 1; m.run()
    if unscripted: outcome = "Aborted"; break
    if m.pc == sentinel: outcome = "Returned"; break
regs = {k: getattr(m, k) for k in ("a", "f", "b", "c", "d", "e", "h", "l", "sp")}
if v["cpu"] == "8080": regs["f"] = (regs["f"] & 0xD7) | 0x02   # the flag byte as PUSH PSW stores it
print(json.dumps({"outcome": outcome, "unscriptedReads": unscripted, "regs": regs, "ports": events, "tstates": m.frame_tick - start}))
