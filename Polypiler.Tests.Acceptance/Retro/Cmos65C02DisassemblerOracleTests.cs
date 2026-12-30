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

namespace Polypiler.Tests.Acceptance.Retro;

/// <summary>
/// The 65C02 decoder variants against the independent assembler and disassembler of cc65 2.18 (#1029). That release
/// names the base set <c>65SC02</c> and the Rockwell and WDC sets together <c>65C02</c> (it has no <c>W65C02</c>):
/// <c>ca65 --cpu 65SC02</c> assembles the base part of <c>all-defined.s</c>, <c>--cpu 65C02 -D BITS</c> adds the
/// Rockwell bit instructions and <c>-D WDC</c> also <c>WAI</c> and <c>STP</c>; each is a prefix of the committed
/// <c>all-defined.bin</c>. Each variant's decoder must read its part as <c>da65</c> with the same CPU does, line by
/// line, and the opcodes it reserves must be those <c>da65</c> leaves as <c>.byte</c>. Every comparison is the
/// test's, never Polypiler code's.
/// </summary>
[TestFixture, Category("ExternalInterop"), Layer("basic")]
[RequiresToolchain("cc65")]
public sealed partial class Cmos65C02DisassemblerOracleTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "wdc65c02");

  private static readonly string _config = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "mos6502", "sum8.cfg");

  private const ushort Origin = 0xC000;

  private string _directory = "";

  [SetUp]
  public void CreateWorkingDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-65c02-").FullName;

  [TearDown]
  public void DeleteWorkingDirectory() => Directory.Delete(this._directory, true);

  private sealed class Bytes(byte[] content) : IMachineCodeSource {

    public byte? ByteAt(ulong address) => address >= Origin && address - Origin < (ulong)content.Length ? content[address - Origin] : null;

  }

  /// <summary>The variant, its decoder, the ca65/da65 CPU, the definitions and the bytes of its part.</summary>
  private static readonly (string Cpu, Cpu65C02Variant Variant, string Cc65Cpu, string[] Defines, int Length)[] _parts = [
    ("synertek65c02", Cpu65C02Variant.Synertek, "65SC02", [], 375),
    ("rockwell65c02", Cpu65C02Variant.Rockwell, "65C02", ["-D", "BITS"], 455),
    ("wdc65c02", Cpu65C02Variant.Wdc, "65C02", ["-D", "BITS", "-D", "WDC"], 457)
  ];

  private static IEnumerable<TestCaseData> Parts() => _parts.Select(part => new TestCaseData(part.Cpu).SetArgDisplayNames(part.Cpu));

  private string Run(params string[] argv) {
    var result = new ProcessRunner().Run(argv, TimeSpan.FromSeconds(30));
    Assert.That((result.ExitCode, result.TimedOut), Is.EqualTo((0, false)), result.StandardOutput + result.StandardError);
    return result.StandardOutput;
  }

  /// <summary>One line of <c>da65 --comments 4</c>: the code, then <c>; ADDR BYTES</c>.</summary>
  [GeneratedRegex(@"^(?:\w+:)?\s+(?<code>\S.*?)\s+; (?<address>[0-9A-F]{4}) (?<bytes>(?:[0-9A-F]{2} )+)")]
  private static partial Regex Da65Line();

  /// <summary>A label da65 names after its address, <c>L3456</c>.</summary>
  [GeneratedRegex(@"\bL(?<address>[0-9A-F]{4})\b")]
  private static partial Regex Label();

  /// <summary>What da65 prints for a file loaded at an address: address, byte count, mnemonic and operand in the decoder's syntax.</summary>
  private List<(ushort Address, int Length, string Operation)> Disassemble(string binary, string cpu, ushort start) {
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

  private byte[] Assemble(string cc65Cpu, string[] defines) {
    var source = Path.Combine(this._directory, "all-defined.s");
    File.Copy(Path.Combine(_fixtures, "all-defined.s"), source, true);
    var objectFile = Path.Combine(this._directory, "all-defined.o");
    var binary = Path.Combine(this._directory, "all-defined.bin");
    this.Run(["ca65", "--cpu", cc65Cpu, .. defines, "-o", objectFile, source]);
    this.Run("ld65", "-C", _config, "-o", binary, objectFile);
    return File.ReadAllBytes(binary);
  }

  [TestCaseSource(nameof(Parts))]
  public void Ca65_AssemblesTheVariantsPartOfTheCommittedSuite(string cpu) {
    var part = _parts.Single(candidate => candidate.Cpu == cpu);
    var committed = File.ReadAllBytes(Path.Combine(_fixtures, "all-defined.bin"));
    Assert.That(committed, Has.Length.EqualTo(457));
    Assert.That(this.Assemble(part.Cc65Cpu, part.Defines), Is.EqualTo(committed[..part.Length]));
  }

  [TestCaseSource(nameof(Parts))]
  public void TheDecoder_ReadsItsPartAsDa65(string cpu) {
    var part = _parts.Single(candidate => candidate.Cpu == cpu);
    var bytes = File.ReadAllBytes(Path.Combine(_fixtures, "all-defined.bin"))[..part.Length];
    var sink = new DiagnosticBag();
    var decoded = new Cmos65C02Decoder(part.Variant).Sweep(new Bytes(bytes), Origin, (ushort)(Origin + bytes.Length - 1), sink);
    Assert.That(sink.Items, Is.Empty, string.Join("; ", sink.Items));
    var defined = OpcodeTable.For(cpu).Where(info => info is { Reserved: false }).Select(info => info!.Opcode).ToList();
    Assert.That(decoded.Select(instruction => instruction.Opcode).Order(), Is.EqualTo(defined), "one instruction per defined opcode of the variant");

    // The source: one instruction per line, the mnemonic first.
    var lines = File.ReadAllLines(Path.Combine(_fixtures, "all-defined.s")).Where(line => line.StartsWith("        ", StringComparison.Ordinal) && !line.TrimStart().StartsWith('.')).Take(decoded.Count);
    Assert.That(lines.Select(line => line.Trim().Split(' ')[0].ToUpperInvariant()), Is.EqualTo(decoded.Select(instruction => DisassemblyFormatter.Operation(instruction).Split(' ')[0])));

    // da65 splits an instruction a branch target falls into, so each instruction is disassembled alone at its address.
    var listing = decoded.SelectMany((instruction, index) => {
      var single = Path.Combine(this._directory, $"{index:D3}.bin");
      File.WriteAllBytes(single, bytes[(instruction.Address - Origin)..(instruction.Address - Origin + instruction.Length)]);
      return this.Disassemble(single, part.Cc65Cpu, instruction.Address);
    }).ToList();
    Assert.That(decoded.Select(instruction => (instruction.Address, (int)instruction.Length, DisassemblyFormatter.Operation(instruction))), Is.EqualTo(listing));
  }

  /// <summary>
  /// The reserved opcodes of a variant are the bytes da65 does not decode with its CPU; on the Rockwell part cc65's
  /// 65C02, which includes the WDC set, decodes <c>WAI</c> and <c>STP</c> as well.
  /// </summary>
  [TestCaseSource(nameof(Parts))]
  public void TheReservedOpcodes_AreWhatDa65LeavesAsBytes(string cpu) {
    var part = _parts.Single(candidate => candidate.Cpu == cpu);
    var reserved = OpcodeTable.For(cpu).Where(info => info!.Reserved).Select(info => info!.Opcode).ToArray();
    var binary = Path.Combine(this._directory, "reserved.bin");
    File.WriteAllBytes(binary, reserved);
    var listing = this.Disassemble(binary, part.Cc65Cpu, Origin);
    var expected = reserved.Select(opcode => cpu == "rockwell65c02" && opcode is 0xCB or 0xDB ? (opcode == 0xCB ? "WAI" : "STP") : $".BYTE ${opcode:X2}");
    Assert.That(listing.Select(line => line.Operation), Is.EqualTo(expected));
  }

}
