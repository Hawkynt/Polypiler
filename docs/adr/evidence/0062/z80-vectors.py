# Runs SingleStepTests/z80 sample cases through kosarev's z80 package (Z80Machine) and reports agreement.
import json, os, sys, time, collections, z80
d = sys.argv[1]
REGS8 = "a b c d e f h l i".split()
tot = collections.Counter(); ok = collections.Counter(); okdoc = collections.Counter(); okcyc = collections.Counter(); okports = collections.Counter(); stuck = collections.Counter()
fails = collections.defaultdict(list)
t0 = time.time(); ncases = 0
for name in sorted(os.listdir(d)):
    group = name[:-5]
    for case in json.load(open(os.path.join(d, name))):
        ini, fin = case["initial"], case["final"]
        m = z80.Z80Machine()
        mem = bytearray(65536)
        for a, v in ini["ram"]: mem[a] = v
        m.set_memory_block(0, bytes(mem))
        for r in REGS8: setattr(m, r, ini[r])
        m.r = ini["r"]
        for r in ("ix", "iy", "sp", "pc"): setattr(m, r, ini[r])
        m.alt_af, m.alt_bc, m.alt_de, m.alt_hl = ini["af_"], ini["bc_"], ini["de_"], ini["hl_"]
        m.iff1, m.iff2 = ini["iff1"], ini["iff2"]
        ports_in = [p for p in case.get("ports", []) if p[2] == "r"]
        seen = []
        def inp(port, _q=list(ports_in)):
            v = _q.pop(0)[1] if _q else 0xFF
            seen.append([port, v, "r"]); return v
        def outp(port, value):
            seen.append([port, value, "w"])
        m.set_input_callback(inp); m.set_output_callback(outp)
        before = m.frame_tick
        m.ticks_to_stop = 1
        m.run()
        steps = 0
        while str(m.index_rp_kind) != 'hl' and steps < 16:
            m.ticks_to_stop = 1
            m.run()
            steps += 1
        if steps >= 16: stuck[group] += 1
        ticks = m.frame_tick - before
        got = {r: getattr(m, r) for r in REGS8 + ["r", "ix", "iy", "sp", "pc"]}
        got.update(af_=m.alt_af, bc_=m.alt_bc, de_=m.alt_de, hl_=m.alt_hl, iff1=m.iff1, iff2=m.iff2)
        memv = m.memory
        bad = [k for k in got if got[k] != fin[k]]
        bad += ["ram@%04x" % a for a, v in fin["ram"] if memv[a] != v]
        baddoc = [b for b in bad if b != "f"] + (["f"] if (got["f"] & 0xD7) != (fin["f"] & 0xD7) else [])
        cyc_ok = ticks == len(case["cycles"])
        ports_ok = sorted(map(tuple, seen)) == sorted(map(tuple, case.get("ports", [])))
        tot[group] += 1; ncases += 1
        if not bad: ok[group] += 1
        else: fails[group].append(bad[:4])
        if not baddoc: okdoc[group] += 1
        if cyc_ok: okcyc[group] += 1
        if ports_ok: okports[group] += 1
el = time.time() - t0
res = {g: dict(cases=tot[g], full=ok[g], documentedFlags=okdoc[g], cycles=okcyc[g], ports=okports[g], prefixUnterminated=stuck[g], firstFailure=(fails[g][0] if fails[g] else None)) for g in tot}
json.dump(res, open(sys.argv[2], "w"), indent=0)
S = lambda c: sum(c.values())
print(f"files {len(tot)} cases {ncases} full {S(ok)} docflags {S(okdoc)} cycles {S(okcyc)} ports {S(okports)} stuck {S(stuck)} wall {el:.2f}s per100 {100*el/ncases*1000:.1f}ms")
