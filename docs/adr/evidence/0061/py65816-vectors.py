# Runs SingleStepTests/65816 sample cases through tmr4/py65816 (py65 fork) and reports agreement.
import json, os, sys, time, collections
sys.path.insert(0, "tmr4-py65816")
from py65816.devices.mpu65c816 import MPU
class Mem(dict):
    def __getitem__(self, k): return self.get(k, 0)
tot=ok=cyc=0; errs=0; t0=time.time(); per={}
for n in sorted(os.listdir("v65816")):
    t=o=0
    for c in json.load(open("v65816/"+n)):
        ini, fin = c["initial"], c["final"]
        mem = Mem({a: v for a, v in ini["ram"]})
        m = MPU(memory=mem)
        m.pc = ini["pc"]; m.sp = (ini["s"] & 0xFF) if ini["e"] else ini["s"]; m.p = ini["p"]; m.x = ini["x"]; m.y = ini["y"]
        m.a = ini["a"] & 0xFF if ini["e"] or (ini["p"] & 0x20) else ini["a"]; m.b = ini["a"] >> 8
        m.dbr = ini["dbr"]; m.dpr = ini["d"]; m.pbr = ini["pbr"]; m.mode = ini["e"]
        try:
            before = m.processorCycles; m.step(); ran = True
        except Exception:
            ran = False; errs += 1
        good = False
        if ran:
            a = (m.b << 8 | (m.a & 0xFF)) if (m.mode or (m.p & 0x20)) else m.a
            got = dict(pc=m.pc, s=(0x100 | (m.sp & 0xFF)) if m.mode else m.sp, p=m.p, a=a, x=m.x, y=m.y, dbr=m.dbr, d=m.dpr, pbr=m.pbr, e=m.mode)
            good = all(got[k] == fin[k] for k in got) and all(mem[a] == v for a, v in fin["ram"])
            if m.processorCycles - before == len(c["cycles"]): cyc += 1
        t += 1; o += good
    per[n] = (t, o); tot += t; ok += o
el=time.time()-t0
json.dump(per, open("py816.json","w"))
print(f"cases {tot} full {ok} cycles {cyc} exceptions {errs} files-fully-agreeing {sum(1 for t,o in per.values() if t==o)} wall {el:.1f}s per100 {100*el/tot*1000:.1f}ms")
