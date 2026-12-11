using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Mos6502.Assembly;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The 6502 assembler against the independent ca65 and ld65 of cc65 2.18 (#1019): the text the assembler writes for a
/// program is assembled and linked by them, and their bytes must equal the assembler's own. The programs are the
/// checksum routine <c>sum8</c>, every documented (mnemonic, mode) pair of the NMOS table, and the relaxation case
/// <c>relax.items.json</c>.
/// </summary>
[TestFixture, Category("ExternalInterop"), Layer("basic")]
[RequiresToolchain("cc65")]
public sealed class Mos6502AssemblerCrossTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502");

  private static readonly string _config = Path.Combine(_fixtures, "sum8.cfg");

  /// <summary>The items of <c>sum8.s</c> at <c>$C000</c>.</summary>
  internal static IReadOnlyList<AsmItem> Sum8 { get; } = [
    new Origin(0xC000),
    new Instruction(Mnemonic.LDA, AddressingMode.Immediate, Operand.Number(0)),
    new Instruction(Mnemonic.TAY, AddressingMode.Implied),
    new LabelDef("loop"),
    new Instruction(Mnemonic.CLC, AddressingMode.Implied),
    new Instruction(Mnemonic.ADC, AddressingMode.IndirectIndexedY, Operand.Number(0xFB)),
    new Instruction(Mnemonic.INY, AddressingMode.Implied),
    new Instruction(Mnemonic.CPY, AddressingMode.Absolute, Operand.Number(0xFD)),
    new Instruction(Mnemonic.BNE, AddressingMode.Relative, Operand.Of("loop")),
    new Instruction(Mnemonic.STA, AddressingMode.Absolute, Operand.Number(0xFE)),
    new Instruction(Mnemonic.RTS, AddressingMode.Implied)
  ];

  /// <summary>Writes the items' text, assembles it with ca65 and links it with ld65 under a configuration; returns the bytes.</summary>
  internal static byte[] Ca65(IReadOnlyList<AsmItem> items, string config) {
    var directory = Directory.CreateTempSubdirectory("polypiler-ca65-").FullName;
    try {
      var file = new Mos6502Assembler().Write("program", AsmTextWriter.ToLines(items));
      var source = Path.Combine(directory, file.Path);
      File.WriteAllText(source, file.Content);
      Run("ca65", "-o", Path.Combine(directory, "program.o"), source);
      Run("ld65", "-C", config, "-o", Path.Combine(directory, "program.bin"), Path.Combine(directory, "program.o"));
      return File.ReadAllBytes(Path.Combine(directory, "program.bin"));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static void Run(params string[] argv) {
    var result = new ProcessRunner().Run(argv, TimeSpan.FromSeconds(30));
    Assert.That((result.ExitCode, result.TimedOut), Is.EqualTo((0, false)), result.StandardOutput + result.StandardError);
  }

  private static byte[] Own(IReadOnlyList<AsmItem> items) {
    var sink = new DiagnosticBag();
    var assembled = new Mos6502Assembler().Assemble(items, sink);
    Assert.That((sink.Items, assembled.Fixups), Is.EqualTo((Array.Empty<Diagnostic>(), System.Collections.Immutable.ImmutableArray<Fixup>.Empty)), string.Join("; ", sink.Items));
    return [.. assembled.Segments[BranchRelaxation.DefaultSegment].Bytes];
  }

  [Test]
  public void Sum8_IsWhatCa65AndLd65Make_AndTheCommittedImage() {
    var own = Own(Sum8);
    Assert.That(own, Is.EqualTo(File.ReadAllBytes(Path.Combine(_fixtures, "sum8.bin"))));
    Assert.That(Ca65(Sum8, _config), Is.EqualTo(own));
  }

  /// <summary>Every documented pair once, with the operands <c>$12</c> and <c>$3456</c>; branches go back to the start, absolute forms are forced.</summary>
  [Test]
  public void EveryDocumentedPair_IsWhatCa65AndLd65Make() {
    var items = new List<AsmItem> { new Origin(0xC000), new LabelDef("top") };
    foreach (var info in OpcodeTable.Documented) {
      var operand = info.Mode switch {
        AddressingMode.Relative => Operand.Of("top"),
        AddressingMode.Implied or AddressingMode.Accumulator => default,
        _ => Operand.Number(info.Length == 2 ? 0x12 : 0x3456)
      };
      items.Add(new Instruction(info.Mnemonic, info.Mode, operand) { ForceAbsolute = true });
    }

    var own = Own(items);
    Assert.That(Ca65(items, _config), Is.EqualTo(own));
    var decoded = new Mos6502Decoder().Sweep(new Image(own), 0xC000, (ushort)(0xC000 + own.Length - 1), new DiagnosticBag());
    Assert.That(decoded.Select(instruction => instruction.Opcode), Has.Member(OpcodeTable.Documented[^1].Opcode));
  }

  [Test]
  public void TheRelaxationCase_IsWhatCa65AndLd65Make() {
    var lines = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(_fixtures, "relax.items.json")))!;
    var items = lines.SelectMany(AsmItemText.Parse).ToList();
    var plan = BranchRelaxation.Relax(items, new DiagnosticBag());
    var branches = Enumerable.Range(0, items.Count).Where(index => items[index] is Instruction { Mode: AddressingMode.Relative }).ToList();
    Assert.That(branches.Select(plan.IsLong), Has.Member(true).And.Member(false), "the case has long and short branches");
    Assert.That(Ca65(items, _config), Is.EqualTo(Own(items)));
  }

  private sealed class Image(byte[] content) : Polypiler.Core.MachineSemantics.Ports.IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= 0xC000 && address - 0xC000 < (ulong)content.Length ? content[address - 0xC000] : null;

  }

}
