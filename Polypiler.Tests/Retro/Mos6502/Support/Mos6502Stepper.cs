using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics;
using Polypiler.Core.MachineSemantics.Interpreter;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Retro.Mos6502;

/// <summary>One instruction stepped through MachineIR: decoded from the state's memory, expanded, wrapped and interpreted.</summary>
/// <param name="Fragment">The fragment of the instruction.</param>
/// <param name="Execution">The interpretation of the wrapped fragment.</param>
public sealed record Mos6502Step(MachineFragment Fragment, MachineExecution Execution);

/// <summary>
/// Runs single 6502 instructions on a <see cref="MachineState"/> of the profile <c>mos6502</c> the way the
/// vectors of SingleStepTests describe them: the instruction at <c>PC</c> is decoded by
/// <see cref="Mos6502Decoder"/> and expanded by <see cref="Mos6502Semantics"/>; the fragment becomes a
/// function that also writes the successor into <c>PC</c> — the next instruction, the known target, or the
/// value the fragment computes last (the branch condition selects between target and next) — and is
/// verified and run by <see cref="MachineInterpreter"/>.
/// </summary>
public static class Mos6502Stepper {

  /// <summary>The profile <c>spec/machine/mos6502.yaml</c>.</summary>
  public static IsaProfile Profile { get; } = new MachineProfileCatalog([Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "machine")]).Find("mos6502")!;

  private sealed class Source(MachineState state) : IMachineCodeSource {
    public byte? ByteAt(ulong address) => state.Memory.Read(address);
  }

  /// <summary>A state with every register, the status byte and the given bytes.</summary>
  /// <param name="pc">The program counter.</param>
  /// <param name="s">The stack pointer.</param>
  /// <param name="a">The accumulator.</param>
  /// <param name="x">X.</param>
  /// <param name="y">Y.</param>
  /// <param name="p">The status byte.</param>
  /// <returns>The state.</returns>
  public static MachineState State(ushort pc, byte s = 0xFF, byte a = 0, byte x = 0, byte y = 0, byte p = 0x20) {
    var state = new MachineState(Profile);
    state.SetRegister("PC", pc).SetRegister("SP", s).SetRegister("A", a).SetRegister("X", x).SetRegister("Y", y).SetRegister("P", p);
    return state;
  }

  /// <summary>Expands the instruction at an address of a state's memory.</summary>
  /// <param name="state">The state.</param>
  /// <param name="address">The address.</param>
  /// <param name="sink">Receives what the decoder and the semantics report.</param>
  /// <returns>The decoded instruction and its fragment.</returns>
  public static (DisassembledInstruction Instruction, MachineFragment Fragment) Expand(MachineState state, ushort address, IDiagnosticSink sink) {
    var instruction = new Mos6502Decoder().Disassemble(new Source(state), address, Mos6502Decoder.Nmos, sink)
      ?? throw new AssertionException($"no instruction at {address:X4}");
    return (instruction, new Mos6502Semantics().Expand(instruction, Profile, sink));
  }

  /// <summary>The function that runs a fragment and leaves its successor in <c>PC</c>.</summary>
  /// <param name="instruction">The decoded instruction.</param>
  /// <param name="fragment">Its fragment.</param>
  /// <returns>The function.</returns>
  public static MachineFunction Wrap(DisassembledInstruction instruction, MachineFragment fragment) {
    var next = (instruction.Address + (ulong)instruction.Length) & 0xFFFF;
    MachineOperand? last = fragment.Instructions.LastOrDefault(each => each.Result is not null)?.Result is { } name ? new MachineValue(name) : null;
    var body = fragment.Instructions.ToBuilder();
    MachineInstruction Pc(MachineOperand value) => MachineInstruction.Create(MachineOpcode.RegWrite, MachineType.U16, null, new MachineStorage("PC"), value);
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

    body.Add(MachineInstruction.Create(MachineOpcode.Ret, MachineType.Void, null));
    return new("step", [new("entry", body.ToImmutable())]);
  }

  /// <summary>Steps the instruction at <c>PC</c>; the fragment must verify.</summary>
  /// <param name="state">The state, changed by the step.</param>
  /// <returns>The step.</returns>
  public static Mos6502Step Step(MachineState state) {
    var sink = new DiagnosticBag();
    var (instruction, fragment) = Expand(state, (ushort)state.Register("PC")!.Value, sink);
    Assert.That(sink.Items, Is.Empty);
    var module = new MachineModule(Profile, [Wrap(instruction, fragment)]);
    var problems = MachineVerifier.Verify(module);
    if (!problems.IsEmpty)
      throw new AssertionException(string.Join("\n", problems) + "\n" + MachineSyntax.Print(module));
    return new(fragment, MachineInterpreter.Run(module, "step", state));
  }

  /// <summary>The flags of a state as a status byte with bit 5 set and B clear.</summary>
  /// <param name="state">The state.</param>
  /// <returns>The byte.</returns>
  public static byte Status(MachineState state)
    => StatusByte.Pack(new(Flag(state, "N"), Flag(state, "V"), Flag(state, "D"), Flag(state, "I"), Flag(state, "Z"), Flag(state, "C")), false);

  private static bool Flag(MachineState state, string name) => state.Flag(name) ?? throw new AssertionException($"flag {name} has no value");

  /// <summary>Places bytes from an address on.</summary>
  /// <param name="state">The state.</param>
  /// <param name="address">The first address.</param>
  /// <param name="hex">The bytes as hex pairs, spaces allowed.</param>
  /// <returns>The state.</returns>
  public static MachineState Bytes(this MachineState state, ushort address, string hex) {
    state.Memory.Write(address, (ImmutableArray<byte>)[.. Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal))]);
    return state;
  }

}
