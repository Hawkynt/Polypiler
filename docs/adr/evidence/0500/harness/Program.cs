using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Interpreter;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Profiles;

namespace InstructionDescriptions;

/// <summary>
/// The experiment of #2225 (ADR 0500). Arguments: the repository root and the evidence folder. Generates a
/// decoder and an encoder from the encoding table (option 3) and MachineIR semantics from the semantics
/// file (option 2), and compares them, opcode by opcode, with the hand-written <see cref="Mos6502Decoder"/>,
/// <see cref="OpcodeTable"/> and <see cref="Mos6502Semantics"/>, and with the hardware-validated
/// SingleStepTests vectors. Writes <c>agreement.tsv</c> and <c>summary.txt</c> into the evidence folder.
/// </summary>
internal static class Program {

  private const int RandomCases = 200;

  private static int Main(string[] args) {
    var (root, evidence) = (args[0], args[1]);
    var description = Description.Load(Path.Combine(root, "spec/binary/mos6502/instructions.yaml"), Path.Combine(evidence, "mos6502.semantics.yaml"));
    var profile = new MachineProfileCatalog([Path.Combine(root, "spec", "machine")]).Find("mos6502")!;
    var codec = new TableCodec(description);
    var generator = new SemanticsGenerator(description);

    var decodeProblems = DecoderAgreement(codec);
    var (encodeProblems, pairs) = EncoderAgreement(codec);
    var rows = new StringBuilder("opcode\tmnemonic\tmode\tdecode\tencode\tsemantics-vs-hand-written\tsemantics-vs-vectors\n");
    var totals = new Dictionary<string, int>(StringComparer.Ordinal);
    foreach (var row in description.Rows.Where(row => row.Documented).OrderBy(row => row.Opcode)) {
      var decode = decodeProblems.GetValueOrDefault(row.Opcode, 0) == 0 ? "agree" : $"{decodeProblems[row.Opcode]} differ";
      var encode = encodeProblems.GetValueOrDefault(row.Opcode, 0) == 0 ? "agree" : $"{encodeProblems[row.Opcode]} differ";
      var handWritten = row.Mnemonic is "ADC" or "SBC" ? "n/a (no hand-written semantics, #1026)" : Ratio(HandWritten(row, codec, generator, profile), RandomCases);
      var vectors = Ratio(Vectors(row, root, evidence, codec, generator, profile, out var cases), cases);
      rows.Append(CultureInfo.InvariantCulture, $"0x{row.Opcode:X2}\t{row.Mnemonic}\t{row.Mode}\t{decode}\t{encode}\t{handWritten}\t{vectors}\n");
      Count(totals, "decode", decode == "agree");
      Count(totals, "encode", encode == "agree");
      if (!handWritten.StartsWith("n/a", StringComparison.Ordinal))
        Count(totals, "hand-written", handWritten.StartsWith($"{RandomCases}/", StringComparison.Ordinal));
      Count(totals, "vectors", vectors.StartsWith($"{cases}/", StringComparison.Ordinal));
    }

    File.WriteAllText(Path.Combine(evidence, "agreement.tsv"), rows.ToString());
    var summary = new StringBuilder();
    summary.Append(CultureInfo.InvariantCulture, $"documented opcodes: {description.Rows.Count(row => row.Documented)}\n");
    summary.Append(CultureInfo.InvariantCulture, $"decoder, all 256 byte values x 3 addresses x 4 operand patterns: {totals["decode"]} of 151 documented opcodes agree; undocumented values refused by both: {(decodeProblems.GetValueOrDefault(-1, 0) == 0 ? "yes" : "no")}\n");
    summary.Append(CultureInfo.InvariantCulture, $"encoder, 3 operands per opcode and decode(encode(x)) = x: {totals["encode"]} of 151 agree; (mnemonic, mode) pairs the ISA lacks refused by both: {pairs}\n");
    summary.Append(CultureInfo.InvariantCulture, $"semantics vs Mos6502Semantics, {RandomCases} random states each: {totals["hand-written"]} of 135 opcodes agree on every state\n");
    summary.Append(CultureInfo.InvariantCulture, $"semantics vs SingleStepTests vectors: {totals["vectors"]} of 151 opcodes agree on every case\n");
    File.WriteAllText(Path.Combine(evidence, "summary.txt"), summary.ToString());
    Console.Write(summary);
    return 0;
  }

  private static void Count(Dictionary<string, int> totals, string key, bool agrees) => totals[key] = totals.GetValueOrDefault(key) + (agrees ? 1 : 0);

  private static string Ratio(int agreeing, int cases) => $"{agreeing}/{cases}";

  private static string ModeName(AddressingMode mode) => char.ToLowerInvariant(mode.ToString()[0]) + mode.ToString()[1..];

  /// <summary>Every byte value at three addresses with four operand patterns; -1 counts the undocumented values one side accepts.</summary>
  private static Dictionary<int, int> DecoderAgreement(TableCodec codec) {
    var problems = new Dictionary<int, int>();
    var decoder = new Mos6502Decoder();
    foreach (var address in new ushort[] { 0x0000, 0x1234, 0xFFFE })
    foreach (var operand in new[] { (0x00, 0x00), (0xFF, 0xFF), (0x80, 0x7F), (0x7F, 0x80) })
    for (var opcode = 0; opcode < 256; opcode++) {
      var bytes = new Dictionary<ushort, byte> { [address] = (byte)opcode, [(ushort)(address + 1)] = (byte)operand.Item1, [(ushort)(address + 2)] = (byte)operand.Item2 };
      var expected = decoder.Disassemble(new Bytes(bytes), address, Mos6502Decoder.Nmos, new DiagnosticBag())?.Payload as Mos6502Instruction?;
      var actual = codec.Decode(at => bytes.TryGetValue(at, out var value) ? value : null, address);
      var same = (expected, actual) switch {
        (null, null) => true,
        ({ } e, { } a) => e.Mnemonic.ToString() == a.Row.Mnemonic && ModeName(e.Mode) == a.Row.Mode && e.Operand == a.Operand && e.Length == a.Row.Length && e.BranchTarget == a.Target,
        _ => false
      };
      if (!same)
        problems[OpcodeTable.Lookup((byte)opcode) is null ? -1 : opcode] = problems.GetValueOrDefault(OpcodeTable.Lookup((byte)opcode) is null ? -1 : opcode) + 1;
    }

    return problems;
  }

  /// <summary>Three operands per documented opcode against <see cref="OpcodeTable.Find"/>, and every pair of mnemonic and mode.</summary>
  private static (Dictionary<int, int> Problems, string Pairs) EncoderAgreement(TableCodec codec) {
    var problems = new Dictionary<int, int>();
    foreach (var info in OpcodeTable.Documented) {
      var bytes = OpcodeTable.OperandBytes(info.Mode);
      foreach (var operand in bytes == 0 ? [0] : bytes == 1 ? new[] { 0x00, 0x7F, 0xFF } : [0x0000, 0x1234, 0xFFFF]) {
        var expected = new byte[1 + bytes];
        expected[0] = OpcodeTable.Find(info.Mnemonic, info.Mode)!.Value;
        for (var index = 0; index < bytes; index++)
          expected[1 + index] = (byte)(operand >> (8 * index));
        var actual = codec.Encode(info.Mnemonic.ToString(), ModeName(info.Mode), operand);
        var map = actual?.Select((value, index) => (value, index)).ToDictionary(pair => (ushort)(0x4000 + pair.index), pair => pair.value);
        var back = map is null ? null : codec.Decode(at => map.TryGetValue(at, out var value) ? value : null, 0x4000);
        if (actual is null || !actual.SequenceEqual(expected) || back is not { } decoded || decoded.Operand != operand || decoded.Row.Opcode != info.Opcode)
          problems[info.Opcode] = problems.GetValueOrDefault(info.Opcode) + 1;
      }

      if (codec.Encode(info.Mnemonic.ToString(), ModeName(info.Mode), bytes == 0 ? 1 : 1 << (8 * bytes)) is not null)
        problems[info.Opcode] = problems.GetValueOrDefault(info.Opcode) + 1;
    }

    var pairs = 0;
    var agree = 0;
    foreach (var mnemonic in Enum.GetValues<Mnemonic>())
    foreach (var mode in Enum.GetValues<AddressingMode>()) {
      pairs++;
      if ((OpcodeTable.Find(mnemonic, mode) is null) == (codec.Encode(mnemonic.ToString(), ModeName(mode), 0) is null))
        agree++;
    }

    return (problems, $"{agree} of {pairs} pairs agree");
  }

  private sealed class Bytes(Dictionary<ushort, byte> bytes) : IMachineCodeSource {
    public byte? ByteAt(ulong address) => bytes.TryGetValue((ushort)address, out var value) ? value : null;
  }

  private sealed class StateSource(MachineState state) : IMachineCodeSource {
    public byte? ByteAt(ulong address) => state.Memory.Read(address);
  }

  /// <summary>Random states, each run through the hand-written and the generated semantics; the number of states on which both end alike.</summary>
  private static int HandWritten(Encoding row, TableCodec codec, SemanticsGenerator generator, IsaProfile profile) {
    var random = new SplitMix64(0x2225_0000UL + row.Opcode);
    var agreeing = 0;
    for (var index = 0; index < RandomCases; index++) {
      var pc = (ushort)random.Next();
      var bytes = new[] { row.Opcode, (byte)random.Next(), (byte)random.Next() };
      var initial = RandomState(profile, random, pc, bytes, row.Mode);
      var expected = Clone(initial, profile);
      var actual = Clone(initial, profile);
      var sink = new DiagnosticBag();
      var instruction = new Mos6502Decoder().Disassemble(new StateSource(expected), pc, Mos6502Decoder.Nmos, sink)!;
      var fragment = new Mos6502Semantics().Expand(instruction, profile, sink);
      var left = Run(profile, WrapHandWritten(instruction, fragment), expected);
      var right = Run(profile, WrapGenerated(codec, generator, actual, pc), actual);
      if (left && right && Same(expected, actual))
        agreeing++;
    }

    return agreeing;
  }

  /// <summary>The vectors of the opcode: the repository's sample of 200, or the first 100 of the evidence sample for ADC and SBC.</summary>
  private static int Vectors(Encoding row, string root, string evidence, TableCodec codec, SemanticsGenerator generator, IsaProfile profile, out int cases) {
    var name = row.Opcode.ToString("x2", CultureInfo.InvariantCulture) + ".json";
    var path = File.Exists(Path.Combine(root, "tests/fixtures/retro/singlestep/6502", name))
      ? Path.Combine(root, "tests/fixtures/retro/singlestep/6502", name)
      : Path.Combine(evidence, "singlestep", name);
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    var vectors = document.RootElement.EnumerateArray().ToList();
    cases = vectors.Count;
    var agreeing = 0;
    foreach (var vector in vectors) {
      var initial = vector.GetProperty("initial");
      var final = vector.GetProperty("final");
      var state = new MachineState(profile);
      foreach (var register in new[] { ("PC", "pc"), ("SP", "s"), ("A", "a"), ("X", "x"), ("Y", "y"), ("P", "p") })
        state.SetRegister(register.Item1, initial.GetProperty(register.Item2).GetUInt64());
      foreach (var cell in initial.GetProperty("ram").EnumerateArray())
        state.Memory.Write(cell[0].GetUInt64(), (byte)cell[1].GetInt32());
      if (!Run(profile, WrapGenerated(codec, generator, state, (ushort)state.Register("PC")!.Value), state))
        continue;

      var same = state.Register("PC") == final.GetProperty("pc").GetUInt64() && state.Register("SP") == final.GetProperty("s").GetUInt64()
        && state.Register("A") == final.GetProperty("a").GetUInt64() && state.Register("X") == final.GetProperty("x").GetUInt64()
        && state.Register("Y") == final.GetProperty("y").GetUInt64() && (state.Register("P")! & 0xCF) == (final.GetProperty("p").GetUInt64() & 0xCF)
        && final.GetProperty("ram").EnumerateArray().All(cell => state.Memory.Read(cell[0].GetUInt64()) == cell[1].GetInt32());
      if (same)
        agreeing++;
    }

    return agreeing;
  }

  /// <summary>Random registers and flags; random bytes on every page the instruction may read; the instruction at <paramref name="pc"/>.</summary>
  private static MachineState RandomState(IsaProfile profile, SplitMix64 random, ushort pc, byte[] bytes, string mode) {
    var state = new MachineState(profile);
    state.SetRegister("PC", pc).SetRegister("SP", (byte)random.Next()).SetRegister("A", (byte)random.Next())
      .SetRegister("X", (byte)random.Next()).SetRegister("Y", (byte)random.Next()).SetRegister("P", (byte)random.Next() | 0x20UL);
    // The instruction first; a page filled later keeps its bytes, so a pointer read below is the one the instruction reads.
    for (var index = 0; index < 3; index++)
      state.Memory.Write((ushort)(pc + index), bytes[index]);
    void Page(int page) {
      for (var offset = 0; offset < 256; offset++) {
        var address = (ulong)(((page & 0xFF) << 8) | offset);
        var value = (byte)random.Next();
        if (state.Memory.Read(address) is null)
          state.Memory.Write(address, value);
      }
    }

    Page(0);
    Page(1);
    Page(0xFF);
    var operand = state.Memory.Read((ushort)(pc + 1))!.Value | (state.Memory.Read((ushort)(pc + 2))!.Value << 8);
    if (mode is "absolute" or "absoluteX" or "absoluteY" or "indirect") {
      Page(operand >> 8);
      Page((operand >> 8) + 1);
    }

    if (mode == "indexedIndirectX") {
      var pointer = (bytes[1] + (int)state.Register("X")!.Value) & 0xFF;
      Page(state.Memory.Read((ulong)((pointer + 1) & 0xFF))!.Value);
    }

    if (mode == "indirectIndexedY") {
      var high = state.Memory.Read((ulong)((bytes[1] + 1) & 0xFF))!.Value;
      Page(high);
      Page(high + 1);
    }

    return state;
  }

  private static MachineState Clone(MachineState state, IsaProfile profile) {
    var copy = new MachineState(profile);
    foreach (var (name, value) in state.Registers)
      copy.SetRegister(name, value);
    foreach (var (name, value) in state.Flags)
      copy.SetFlag(name, value);
    foreach (var (address, value) in state.Memory.Bytes)
      copy.Memory.Write(address, value);
    return copy;
  }

  private static bool Same(MachineState left, MachineState right)
    => left.Registers.OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(right.Registers.OrderBy(pair => pair.Key, StringComparer.Ordinal))
      && left.Flags.OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(right.Flags.OrderBy(pair => pair.Key, StringComparer.Ordinal))
      && left.Memory.Bytes.SequenceEqual(right.Memory.Bytes);

  private static bool Run(IsaProfile profile, MachineFunction function, MachineState state) {
    var module = new MachineModule(profile, [function]);
    if (!MachineVerifier.Verify(module).IsEmpty)
      return false;
    return MachineInterpreter.Run(module, "step", state).Diagnostics.IsEmpty;
  }

  private static MachineInstruction Pc(MachineOperand value) => MachineInstruction.Create(MachineOpcode.RegWrite, MachineType.U16, null, new MachineStorage("PC"), value);

  private static MachineInstruction Return() => MachineInstruction.Create(MachineOpcode.Ret, MachineType.Void, null);

  /// <summary>The hand-written fragment as the tests' <c>Mos6502Stepper.Wrap</c> runs it.</summary>
  private static MachineFunction WrapHandWritten(DisassembledInstruction instruction, MachineFragment fragment) {
    var next = (instruction.Address + (ulong)instruction.Length) & 0xFFFF;
    MachineOperand? last = fragment.Instructions.LastOrDefault(each => each.Result is not null)?.Result is { } name ? new MachineValue(name) : null;
    var body = fragment.Instructions.ToBuilder();
    switch (fragment.Flow) {
      case FlowKind.Sequential:
        body.Add(Pc(new MachineImmediate(next)));
        break;
      case FlowKind.Jump or FlowKind.Call:
        body.Add(Pc(new MachineImmediate(fragment.Targets[0])));
        break;
      case FlowKind.ConditionalJump:
        body.Add(MachineInstruction.Create(MachineOpcode.Select, MachineType.U16, "successor", last!, new MachineImmediate(fragment.Targets[0]), new MachineImmediate(next)));
        body.Add(Pc(new MachineValue("successor")));
        break;
      case FlowKind.Trap:
        body.Insert(body.Count - 1, Pc(last!));
        return new("step", [new("entry", body.ToImmutable())]);
      default:
        body.Add(Pc(last!));
        break;
    }

    body.Add(Return());
    return new("step", [new("entry", body.ToImmutable())]);
  }

  /// <summary>The generated fragment of the instruction at <paramref name="pc"/>, with the successor written to <c>PC</c>.</summary>
  private static MachineFunction WrapGenerated(TableCodec codec, SemanticsGenerator generator, MachineState state, ushort pc) {
    var decoded = codec.Decode(at => state.Memory.Read(at), pc) ?? throw new InvalidOperationException($"no instruction at {pc:X4}");
    var generated = generator.Expand(decoded);
    var body = generated.Body.ToBuilder();
    switch (generated.Leave) {
      case Leave.Next:
        body.Add(Pc(new MachineImmediate(decoded.Next)));
        break;
      case Leave.Goto:
        body.Add(Pc(generated.Successor!));
        break;
      case Leave.Branch:
        body.Add(MachineInstruction.Create(MachineOpcode.Select, MachineType.U16, "successor", generated.Successor!, new MachineImmediate(decoded.Target!.Value), new MachineImmediate(decoded.Next)));
        body.Add(Pc(new MachineValue("successor")));
        break;
      case Leave.Trap:
        body.Insert(body.Count - 1, Pc(generated.Successor!));
        return new("step", [new("entry", body.ToImmutable())]);
    }

    body.Add(Return());
    return new("step", [new("entry", body.ToImmutable())]);
  }

}

/// <summary>SplitMix64, the generator of <c>Polypiler.Core.Verification.Generators</c>, so the states come from the seed alone.</summary>
internal sealed class SplitMix64(ulong seed) {

  private ulong _state = seed;

  public ulong Next() {
    var z = this._state += 0x9E3779B97F4A7C15UL;
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
    return z ^ (z >> 31);
  }

}
