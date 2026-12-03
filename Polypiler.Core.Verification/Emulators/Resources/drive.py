# The driver of the py65 emulator oracle (Polypiler.Core.Verification.Emulators.Py65Oracle, #1023).
#
#   python drive.py request.json image.bin      one JSON object per vector on standard output
#   python drive.py --self-check sample.json    one JSON object: how many single-step cases py65 disagrees with
#
# It holds no CPU semantics of its own: every instruction is executed by py65's NMOS 6502
# (py65.devices.mpu6502.MPU). The driver loads the image, applies a vector's initial state, pushes the
# stop address - 1 as the return address, steps the MPU and records what the run showed: writes to
# memory, accesses to the memory-mapped I/O ranges, calls of external routines (recorded, then
# returned from as RTS would), traps on BRK and on opcodes py65 does not implement, and the cycles
# py65 counted from the first instruction through the final RTS.
import json
import sys

from py65.devices import mpu6502


class Memory:
    """The 64 KiB of the machine; reports writes and memory-mapped I/O to the run's event list."""

    def __init__(self, mmio):
        self.cells = bytearray(0x10000)
        self.mmio = mmio
        self.events = None

    def device(self, address):
        return any(start <= address <= end for start, end in self.mmio)

    def __getitem__(self, address):
        address &= 0xFFFF
        value = self.cells[address]
        if self.events is not None and self.device(address):
            self.events.append({"kind": "device", "address": address, "write": False, "value": value})
        return value

    def __setitem__(self, address, value):
        address &= 0xFFFF
        value &= 0xFF
        if self.events is not None:
            if self.device(address):
                self.events.append({"kind": "device", "address": address, "write": True, "value": value})
            else:
                self.events.append({"kind": "memory-write", "address": address, "value": value})
        self.cells[address] = value

    def __len__(self):
        return len(self.cells)


def unimplemented(mpu, opcode):
    return mpu.instruct[opcode].__name__ == "inst_not_implemented"


def run(request, image, vector):
    memory = Memory([(span["start"], span["end"]) for span in request["mmio"]])
    memory.cells[request["load"]:request["load"] + len(image)] = image
    for block in vector["memory"]:
        data = bytes.fromhex(block["hex"])
        memory.cells[block["address"]:block["address"] + len(data)] = data

    mpu = mpu6502.MPU(memory=memory)
    registers = vector["registers"]
    mpu.a, mpu.x, mpu.y, mpu.p = registers["a"], registers["x"], registers["y"], registers["p"]
    stop = request["stop"]
    sp = registers["sp"]
    # The driver's own return address: pushed before the events are recorded, so it is no write of the routine.
    memory.cells[0x100 + sp] = ((stop - 1) >> 8) & 0xFF
    memory.cells[0x100 + ((sp - 1) & 0xFF)] = (stop - 1) & 0xFF
    mpu.sp = (sp - 2) & 0xFF
    mpu.pc = request["entry"]
    externals = {routine["address"]: routine for routine in request["externals"]}
    limit = request["maxCycles"]
    events = []
    memory.events = events
    start = mpu.processorCycles
    outcome = None
    while outcome is None:
        if mpu.pc == stop:
            events.append({"kind": "return"})
            outcome = "returned"
            break
        if mpu.pc in externals:
            routine = externals[mpu.pc]
            values = {"a": mpu.a, "x": mpu.x, "y": mpu.y}
            events.append({"kind": "external", "symbol": routine["name"], "arguments": [values[name] for name in routine["reads"]]})
            memory.events = None
            low = memory.cells[0x100 + ((mpu.sp + 1) & 0xFF)]
            high = memory.cells[0x100 + ((mpu.sp + 2) & 0xFF)]
            memory.events = events
            mpu.sp = (mpu.sp + 2) & 0xFF
            mpu.pc = ((high << 8) | low) + 1 & 0xFFFF
            continue
        memory.events = None
        opcode = memory.cells[mpu.pc]
        memory.events = events
        if opcode == 0x00:
            events.append({"kind": "trap", "trap": "breakpoint", "at": mpu.pc})
            outcome = "trapped"
            break
        if unimplemented(mpu, opcode):
            events.append({"kind": "trap", "trap": "undefined-instruction", "at": mpu.pc})
            outcome = "trapped"
            break
        mpu.step()
        if limit is not None and mpu.processorCycles - start > limit:
            outcome = "budget-exceeded"
    memory.events = None
    return {
        "name": vector["name"],
        "outcome": outcome,
        "registers": {"a": mpu.a, "x": mpu.x, "y": mpu.y, "sp": mpu.sp, "p": mpu.p, "pc": mpu.pc},
        "cycles": mpu.processorCycles - start,
        "events": events,
        "memory": [{"address": span["address"], "hex": bytes(memory.cells[span["address"]:span["address"] + span["length"]]).hex().upper()}
                   for span in request["observe"]],
    }


def self_check(path):
    """Replays single-step cases (SingleStepTests/65x02 format): one instruction each, final state compared."""
    with open(path, encoding="utf-8") as file:
        cases = json.load(file)
    disagreements = []
    for case in cases:
        memory = Memory([])
        initial, final = case["initial"], case["final"]
        for address, value in initial["ram"]:
            memory.cells[address] = value
        mpu = mpu6502.MPU(memory=memory)
        mpu.pc, mpu.sp, mpu.a, mpu.x, mpu.y, mpu.p = initial["pc"], initial["s"], initial["a"], initial["x"], initial["y"], initial["p"]
        start = mpu.processorCycles
        mpu.step()
        actual = {"pc": mpu.pc, "s": mpu.sp, "a": mpu.a, "x": mpu.x, "y": mpu.y, "p": mpu.p | 0x30}
        expected = {name: final[name] | (0x30 if name == "p" else 0) for name in ("pc", "s", "a", "x", "y", "p")}
        wrong = [name for name in expected if expected[name] != actual[name]]
        wrong += ["ram %04X" % address for address, value in final["ram"] if memory.cells[address] != value]
        if mpu.processorCycles - start != len(case["cycles"]):
            wrong.append("cycles")
        if wrong:
            disagreements.append({"name": case["name"], "differs": wrong})
    return {"cases": len(cases), "disagreements": disagreements}


def main(arguments):
    if len(arguments) == 2 and arguments[0] == "--self-check":
        print(json.dumps(self_check(arguments[1]), separators=(",", ":")))
        return 0
    if len(arguments) != 2:
        print("usage: drive.py request.json image.bin | drive.py --self-check sample.json", file=sys.stderr)
        return 2
    with open(arguments[0], encoding="utf-8") as file:
        request = json.load(file)
    with open(arguments[1], "rb") as file:
        image = file.read()
    for vector in request["vectors"]:
        print(json.dumps(run(request, image, vector), separators=(",", ":")))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
