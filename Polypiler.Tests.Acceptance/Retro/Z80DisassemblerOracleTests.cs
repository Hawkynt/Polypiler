using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Core.MachineSemantics.Z80;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The Z80 decoder against the independent assembler and disassembler of z88dk (#1052): <c>z88dk-z80asm</c>
/// assembles <c>all-documented.asm</c>, every documented encoding once, into the committed <c>all-documented.bin</c>,
/// and the decoder must turn those bytes back into the source's mnemonics and operands and into what
/// <c>z88dk-dis</c> prints for them, line by line. <c>z88dk-dis</c>, which decodes the undocumented encodings as
/// well, checks the mnemonic, operands and length of every undocumented row of
/// <c>spec/binary/z80/instructions.yaml</c>. Every comparison is the test's, never Polypiler code's.
/// </summary>
[TestFixture, Category("ExternalInterop"), Layer("basic")]
[RequiresToolchain("z88dk")]
public sealed partial class Z80DisassemblerOracleTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "z80");

  private const ushort Origin = 0x8000;

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-z88dk-").FullName;

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private sealed class Bytes(byte[] content) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= Origin && address - Origin < (ulong)content.Length ? content[address - Origin] : null;

  }

  private string Run(params string[] argv) {
    var result = new ProcessRunner().Run(argv, TimeSpan.FromSeconds(60));
    Assert.That((result.ExitCode, result.TimedOut), Is.EqualTo((0, false)), result.StandardOutput + result.StandardError);
    return result.StandardOutput;
  }

  /// <summary>One instruction line of <c>z88dk-dis</c>: the mnemonic, the operands, then <c>;[addr] bytes</c>.</summary>
  [GeneratedRegex(@"^\s+(?<mnemonic>\S+)(?:\s+(?<operands>\S.*?))?\s+;\[(?<address>[0-9a-f]{4})\] (?<bytes>(?:[0-9a-f]{2} ?)+)$")]
  private static partial Regex DisLine();

  /// <summary>
  /// The instructions <c>z88dk-dis</c> prints for a file loaded at <see cref="Origin"/>: address, byte count and
  /// text in the decoder's syntax. z88dk-dis leaves out the <c>A,</c> of 8-bit <c>ADD</c>, <c>ADC</c> and
  /// <c>SBC</c>, which UM0080 writes; the comparison puts it back.
  /// </summary>
  private List<(ushort Address, int Length, string Text)> Disassemble(string binary) {
    var lines = this.Run("z88dk-dis", "-mz80", "-o", $"0x{Origin:x4}", binary).Split('\n');
    var instructions = new List<(ushort, int, string)>();
    foreach (var match in lines.Select(line => DisLine().Match(line.TrimEnd('\r'))).Where(match => match.Success)) {
      var mnemonic = match.Groups["mnemonic"].Value.ToUpperInvariant();
      var operands = match.Groups["operands"].Value.ToUpperInvariant();
      if (mnemonic is "ADD" or "ADC" or "SBC" && !operands.Contains(','))
        operands = "A," + operands;
      instructions.Add((ushort.Parse(match.Groups["address"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
        match.Groups["bytes"].Value.Trim().Split(' ').Length, operands.Length == 0 ? mnemonic : $"{mnemonic} {operands}"));
    }

    return instructions;
  }

  [Test]
  public void Z80asm_AssemblesTheCommittedSuite() {
    var source = Path.Combine(this._directory, "all-documented.asm");
    File.Copy(Path.Combine(_fixtures, "all-documented.asm"), source);
    this.Run("z88dk-z80asm", "-mz80", "-b", source);
    Assert.That(File.ReadAllBytes(Path.Combine(this._directory, "all-documented.bin")), Is.EqualTo(File.ReadAllBytes(Path.Combine(_fixtures, "all-documented.bin"))));
  }

  [Test]
  public void TheDecoder_ReadsTheSuiteAsTheSourceAndTheDisassembly() {
    var binary = Path.Combine(_fixtures, "all-documented.bin");
    var bytes = File.ReadAllBytes(binary);
    var sink = new DiagnosticBag();
    var decoded = new Z80Decoder().Sweep(new Bytes(bytes), Origin, (ushort)(Origin + bytes.Length - 1), sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    Assert.That(decoded.Select(instruction => instruction.Length), Is.EqualTo(Z80OpcodeTable.Documented.Select(row => row.Length)), "698 instructions, one per documented row");

    // The source: one instruction per line after the comment, relative targets as ASMPC+offset, the two ED
    // forms the assembler would shorten as defb with the instruction in the comment.
    var lines = File.ReadAllLines(Path.Combine(_fixtures, "all-documented.asm")).Where(line => !line.StartsWith(';')).Select(line =>
      (line.Contains("defb", StringComparison.Ordinal) ? line[(line.IndexOf(';', StringComparison.Ordinal) + 1)..].Split(" in its ")[0] : line).Trim().ToUpperInvariant()).ToList();
    Assert.That(decoded.Select(instruction => instruction.BranchTarget is { } target
      ? Z80Formatter.Format(instruction).Replace($"${target:X4}", $"ASMPC+{target - instruction.Address}", StringComparison.Ordinal)
      : Z80Formatter.Format(instruction)), Is.EqualTo(lines));

    Assert.That(decoded.Select(instruction => (instruction.Address, instruction.Length, Z80Formatter.Format(instruction))), Is.EqualTo(this.Disassemble(binary)));
  }

  [Test]
  public void EveryUndocumentedRow_IsWhatZ88dkDisDecodes() {
    var rows = Z80OpcodeTable.Rows.Where(row => !row.Documented).ToList();
    Assert.That(rows, Has.Count.EqualTo(102));

    // Each encoding with its displacement $05 or its immediate $12: a wrong length puts z88dk-dis out of step.
    var expected = new List<(ushort, int, string)>();
    var content = new List<byte>();
    foreach (var row in rows) {
      var opcode = row.Opcode.ToArray();
      byte[] encoding = opcode is [_, 0xCB, var last] ? [opcode[0], 0xCB, 0x05, last] : [.. opcode, .. row.Mode == "immediate" ? new byte[] { 0x12 } : []];
      var operands = row.Operands.Replace("+d", "+$05", StringComparison.Ordinal).Replace(",n", ",$12", StringComparison.Ordinal);
      expected.Add(((ushort)(Origin + content.Count), row.Length, operands.Length == 0 ? row.Mnemonic : $"{row.Mnemonic} {operands}"));
      content.AddRange(encoding);
    }

    var binary = Path.Combine(this._directory, "undocumented.bin");
    File.WriteAllBytes(binary, [.. content]);
    Assert.That(this.Disassemble(binary), Is.EqualTo(expected));
  }

}
