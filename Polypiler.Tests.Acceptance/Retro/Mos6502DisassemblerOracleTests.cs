using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.MachineSemantics.Mos6502;
using Polypiler.Core.MachineSemantics.Ports;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The 6502 decoder against the independent assembler and disassembler of cc65 (#1018): <c>ca65</c> assembles
/// <c>all-documented.s</c>, every documented opcode once, into the committed <c>all-documented.bin</c>, and the
/// decoder must turn those bytes back into the source's mnemonics and operands and into what <c>da65</c> prints
/// for them, line by line. <c>da65 --cpu 6502X</c>, which knows the undocumented opcodes as well, checks the
/// mnemonic, mode and length of all 256 rows of <c>spec/binary/mos6502/instructions.yaml</c>. Every comparison
/// is the test's, never Polypiler code's.
/// </summary>
[TestFixture, Category("ExternalInterop"), Layer("basic")]
[RequiresToolchain("cc65")]
public sealed partial class Mos6502DisassemblerOracleTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502");

  private const ushort Origin = 0xC000;

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-da65-").FullName;

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private sealed class Bytes(byte[] content) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= Origin && address - Origin < (ulong)content.Length ? content[address - Origin] : null;

  }

  private string Run(params string[] argv) {
    var result = new ProcessRunner().Run(argv, TimeSpan.FromSeconds(30));
    Assert.That((result.ExitCode, result.TimedOut), Is.EqualTo((0, false)), result.StandardOutput + result.StandardError);
    return result.StandardOutput;
  }

  /// <summary>One instruction line of <c>da65 --comments 4</c>: the code, then <c>; ADDR BYTES</c>.</summary>
  [GeneratedRegex(@"^(?:\w+:)?\s+(?<code>\S.*?)\s+; (?<address>[0-9A-F]{4}) (?<bytes>(?:[0-9A-F]{2} )+)")]
  private static partial Regex Da65Line();

  /// <summary>A label da65 names after its address, <c>L3456</c>.</summary>
  [GeneratedRegex(@"\bL(?<address>[0-9A-F]{4})\b")]
  private static partial Regex Label();

  /// <summary>The instructions da65 prints for a file loaded at an address, <see cref="Origin"/> unless stated: address, byte count, mnemonic and operand in the decoder's syntax.</summary>
  private List<(ushort Address, int Length, string Operation)> Disassemble(string binary, string cpu, ushort start = Origin) {
    var lines = this.Run("da65", "--cpu", cpu, "--start-addr", $"0x{start:X4}", "--comments", "4", binary).Split('\n');
    var instructions = new List<(ushort, int, string)>();
    foreach (var match in lines.Select(line => Da65Line().Match(line)).Where(match => match.Success)) {
      var code = Label().Replace(match.Groups["code"].Value, label => "$" + label.Groups["address"].Value);
      var parts = code.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
      var operand = parts.Length == 1 ? "" : " " + parts[1].Trim().Replace(",x", ",X", StringComparison.Ordinal).Replace(",y", ",Y", StringComparison.Ordinal);
      operand = operand == " a" ? " A" : operand;
      instructions.Add((ushort.Parse(match.Groups["address"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
        match.Groups["bytes"].Value.Trim().Split(' ').Length, parts[0].ToUpperInvariant() + operand));
    }

    return instructions;
  }

  [Test]
  public void Ca65_AssemblesTheCommittedSuite() {
    var source = Path.Combine(this._directory, "all-documented.s");
    File.Copy(Path.Combine(_fixtures, "all-documented.s"), source);
    var binary = Path.Combine(this._directory, "all-documented.bin");
    this.Run("ca65", "-o", Path.Combine(this._directory, "all-documented.o"), source);
    this.Run("ld65", "-C", Path.Combine(_fixtures, "sum8.cfg"), "-o", binary, Path.Combine(this._directory, "all-documented.o"));
    Assert.That(File.ReadAllBytes(binary), Is.EqualTo(File.ReadAllBytes(Path.Combine(_fixtures, "all-documented.bin"))));
  }

  [Test]
  public void TheDecoder_ReadsTheSuiteAsCa65sSourceAndDa65sListing() {
    var bytes = File.ReadAllBytes(Path.Combine(_fixtures, "all-documented.bin"));
    var source = new Bytes(bytes);
    var sink = new DiagnosticBag();
    var decoded = new Mos6502Decoder().Sweep(source, Origin, (ushort)(Origin + bytes.Length - 1), sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    Assert.That(decoded.Select(instruction => instruction.Opcode), Is.EqualTo(OpcodeTable.Documented.Select(info => info.Opcode)), "151 instructions, one per documented opcode");

    // The source: one instruction per line after the .org, operands $12, $3456, or the branch offset $12.
    var lines = File.ReadAllLines(Path.Combine(_fixtures, "all-documented.s")).SkipWhile(line => !line.Contains(".org", StringComparison.Ordinal)).Skip(1).ToList();
    Assert.That(lines.Select(line => line.Trim().Split(' ')[0].ToUpperInvariant()), Is.EqualTo(decoded.Select(instruction => instruction.Mnemonic.ToString())));
    Assert.That(decoded.Select(instruction => (int)instruction.Operand), Is.EqualTo(decoded.Select(instruction => instruction.Length switch { 1 => 0, 2 => 0x12, _ => 0x3456 })));

    // da65 turns an instruction into .byte lines where a label falls inside it, and the branch offsets $12 of
    // the suite land inside instructions; so it disassembles each instruction alone, at its own address.
    var listing = decoded.SelectMany((instruction, index) => {
      var single = Path.Combine(this._directory, $"{index:D3}.bin");
      File.WriteAllBytes(single, bytes[(instruction.Address - Origin)..(instruction.Address - Origin + instruction.Length)]);
      return this.Disassemble(single, "6502", instruction.Address);
    }).ToList();
    Assert.That(decoded.Select(instruction => (instruction.Address, (int)instruction.Length, DisassemblyFormatter.Operation(instruction))), Is.EqualTo(listing));
  }

  [Test]
  public void EveryRowOfTheTable_IsWhatDa65Decodes_UndocumentedIncluded() {
    var yaml = new YamlStream();
    using (var reader = File.OpenText(Path.Combine(PrototypeFixture.RepositoryRoot, "spec", "binary", "mos6502", "instructions.yaml")))
      yaml.Load(reader);
    var rows = ((YamlSequenceNode)((YamlMappingNode)((YamlMappingNode)yaml.Documents[0].RootNode)["spec"])["instructions"])
      .Cast<YamlMappingNode>().Select(row => (Opcode: Convert.ToByte(Text(row, "opcode")[2..], 16), Mnemonic: Text(row, "mnemonic"), Mode: Text(row, "mode"), Length: int.Parse(Text(row, "length"), CultureInfo.InvariantCulture))).ToList();
    Assert.That(rows, Has.Count.EqualTo(256));

    // Each opcode with as many operand bytes as its row states: a wrong length puts da65 out of step.
    var bytes = rows.SelectMany(row => new byte[] { row.Opcode, 0x12, 0x34 }.Take(row.Length)).ToArray();
    var binary = Path.Combine(this._directory, "all-256.bin");
    File.WriteAllBytes(binary, bytes);
    var listing = this.Disassemble(binary, "6502X");
    Assert.That(listing.Select(line => (line.Operation.Split(' ')[0], Mode(line.Operation), line.Length)), Is.EqualTo(rows.Select(row => (row.Mnemonic, row.Mode, row.Length))));
  }

  private static string Text(YamlMappingNode row, string key) => ((YamlScalarNode)row[key]).Value!;

  /// <summary>The table's mode name of an operand in the decoder's syntax.</summary>
  private static string Mode(string operation) {
    var (mnemonic, operand) = operation.IndexOf(' ', StringComparison.Ordinal) is var blank and > 0 ? (operation[..blank], operation[(blank + 1)..]) : (operation, "");
    if (mnemonic is "BPL" or "BMI" or "BVC" or "BVS" or "BCC" or "BCS" or "BNE" or "BEQ")
      return "relative";
    return operand switch {
      "" => "implied",
      "A" => "accumulator",
      _ when operand.StartsWith('#') => "immediate",
      _ when operand.EndsWith(",X)", StringComparison.Ordinal) => "indexedIndirectX",
      _ when operand.EndsWith("),Y", StringComparison.Ordinal) => "indirectIndexedY",
      _ when operand.StartsWith('(') => "indirect",
      _ => (operand.Split(',')[0].Length == 3 ? "zeroPage" : "absolute") + (operand.EndsWith(",X", StringComparison.Ordinal) ? "X" : operand.EndsWith(",Y", StringComparison.Ordinal) ? "Y" : "")
    };
  }

}
