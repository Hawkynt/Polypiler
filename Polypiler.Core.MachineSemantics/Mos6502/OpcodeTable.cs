using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>One documented opcode of the NMOS 6502, or one opcode of a 65C02 variant (#1029).</summary>
/// <param name="Opcode">The opcode byte.</param>
/// <param name="Mnemonic">The mnemonic.</param>
/// <param name="Mode">The addressing mode.</param>
/// <param name="Length">The instruction's length in bytes.</param>
/// <param name="Cycles">The base cycles, without the page-crossing and branch-taken cycles.</param>
/// <param name="Flags">The flags it writes, as their letters in the order of the table (<c>NVZC</c>).</param>
public sealed record OpcodeInfo(byte Opcode, Mnemonic Mnemonic, AddressingMode Mode, byte Length, byte Cycles, string Flags) {

  /// <summary>The bit number of <c>RMBn</c>, <c>SMBn</c>, <c>BBRn</c> and <c>BBSn</c>; otherwise <see langword="null"/>.</summary>
  public byte? BitIndex { get; init; }

  /// <summary>Whether the data sheet reserves the opcode, which then executes as a <c>NOP</c> of <see cref="Length"/> bytes.</summary>
  public bool Reserved { get; init; }

  /// <summary>The mnemonic as written, with the bit number of a bit instruction: <c>LDA</c>, <c>BBR0</c>.</summary>
  public string Name => this.BitIndex is { } bit ? $"{this.Mnemonic}{bit}" : this.Mnemonic.ToString();

}

/// <summary>
/// The NMOS 6502 opcode matrix (#1018), read from <c>spec/binary/mos6502/instructions.yaml</c>, which the build
/// embeds in this assembly: decoder, encoder and cycle model share the one table and cannot drift apart. The
/// 151 rows marked <c>documented</c> are instructions; the other 105 byte values are none.
/// </summary>
public static class OpcodeTable {

  // The logical name of the embedded table.
  private const string ResourceName = "Polypiler.Core.MachineSemantics.Mos6502.instructions.yaml";

  private static readonly Lazy<(OpcodeInfo?[] ByOpcode, FrozenDictionary<(Mnemonic, AddressingMode), byte> ByPair)> _table = new(() => Build(Read()));

  /// <summary>The documented opcodes in opcode order.</summary>
  public static ImmutableArray<OpcodeInfo> Documented => [.. _table.Value.ByOpcode.OfType<OpcodeInfo>()];

  /// <summary>The documented opcode of a byte value, or <see langword="null"/> for one of the 105 undocumented values.</summary>
  /// <param name="opcode">The byte value.</param>
  /// <returns>The opcode.</returns>
  public static OpcodeInfo? Lookup(byte opcode) => _table.Value.ByOpcode[opcode];

  /// <summary>The opcode byte of a mnemonic in a mode, or <see langword="null"/> when the 6502 has no such instruction (<c>STX abs,X</c>).</summary>
  /// <param name="mnemonic">The mnemonic.</param>
  /// <param name="mode">The mode.</param>
  /// <returns>The byte.</returns>
  public static byte? Find(Mnemonic mnemonic, AddressingMode mode) => _table.Value.ByPair.TryGetValue((mnemonic, mode), out var opcode) ? opcode : null;

  // The CPU names of the 65C02 tables (#1029) and the logical names of their embedded documents.
  private static readonly FrozenDictionary<string, Lazy<ImmutableArray<OpcodeInfo?>>> _variants = new[] { "wdc65c02", "rockwell65c02", "synertek65c02" }
    .ToFrozenDictionary(cpu => cpu, cpu => new Lazy<ImmutableArray<OpcodeInfo?>>(() => BuildVariant(Read($"Polypiler.Core.MachineSemantics.Mos6502.{cpu}.instructions.yaml"))), StringComparer.Ordinal);

  /// <summary>
  /// The opcode table of a CPU by its profile name, one entry per byte value: for <c>mos6502</c> the 151 documented
  /// opcodes, the others <see langword="null"/>; for <c>wdc65c02</c>, <c>rockwell65c02</c> and <c>synertek65c02</c>
  /// (#1029) all 256, the reserved ones marked <see cref="OpcodeInfo.Reserved"/>.
  /// </summary>
  /// <param name="cpu">The CPU name.</param>
  /// <returns>The 256 entries in opcode order.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="cpu"/> is null.</exception>
  /// <exception cref="ArgumentException">No table has that name.</exception>
  public static ImmutableArray<OpcodeInfo?> For(string cpu) {
    ArgumentNullException.ThrowIfNull(cpu);
    if (cpu == "mos6502")
      return [.. _table.Value.ByOpcode];
    return _variants.TryGetValue(cpu, out var table) ? table.Value : throw new ArgumentException($"no opcode table for cpu '{cpu}'; known are mos6502, {string.Join(", ", _variants.Keys.Order(StringComparer.Ordinal))}", nameof(cpu));
  }

  /// <summary>The operand bytes a mode carries after the opcode.</summary>
  /// <param name="mode">The mode.</param>
  /// <returns>0, 1 or 2.</returns>
  public static int OperandBytes(AddressingMode mode) => mode switch {
    AddressingMode.Implied or AddressingMode.Accumulator => 0,
    AddressingMode.Absolute or AddressingMode.AbsoluteX or AddressingMode.AbsoluteY or AddressingMode.Indirect or AddressingMode.AbsoluteIndexedIndirect or AddressingMode.ZeroPageRelative => 2,
    _ => 1
  };

  private static YamlMappingNode Read(string name = ResourceName) {
    using var stream = typeof(OpcodeTable).Assembly.GetManifestResourceStream(name)!;
    using var reader = new StreamReader(stream);
    var yaml = new YamlStream();
    yaml.Load(reader);
    return (YamlMappingNode)yaml.Documents[0].RootNode;
  }

  /// <summary>Builds the lookups from a document of the shape of <c>instructions.yaml</c>; the rows marked <c>documented: false</c> are left out.</summary>
  /// <param name="document">The document.</param>
  /// <returns>The opcodes by byte value and by mnemonic and mode.</returns>
  private static (OpcodeInfo?[] ByOpcode, FrozenDictionary<(Mnemonic, AddressingMode), byte> ByPair) Build(YamlMappingNode document) {
    var byOpcode = new OpcodeInfo?[256];
    var rows = (YamlSequenceNode)((YamlMappingNode)document["spec"])["instructions"];
    foreach (var row in rows.Cast<YamlMappingNode>()) {
      if (Text(row, "documented") != "true")
        continue;

      var opcode = byte.Parse(Text(row, "opcode").AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      var flags = string.Concat(((YamlSequenceNode)row["flags"]).Select(flag => ((YamlScalarNode)flag).Value));
      byOpcode[opcode] = new(opcode, Enum.Parse<Mnemonic>(Text(row, "mnemonic")), Enum.Parse<AddressingMode>(Text(row, "mode"), true),
        byte.Parse(Text(row, "length"), CultureInfo.InvariantCulture), byte.Parse(Text(row, "cycles"), CultureInfo.InvariantCulture), flags);
    }

    return (byOpcode, byOpcode.OfType<OpcodeInfo>().ToFrozenDictionary(info => (info.Mnemonic, info.Mode), info => info.Opcode));
  }

  /// <summary>
  /// Builds a 65C02 table: every row is an opcode; a mnemonic ending in a digit (<c>RMB0</c>) is a bit instruction
  /// with that bit number; <c>reserved: true</c> marks a reserved <c>NOP</c>. A row without cycles has 0.
  /// </summary>
  private static ImmutableArray<OpcodeInfo?> BuildVariant(YamlMappingNode document) {
    var byOpcode = new OpcodeInfo?[256];
    foreach (var row in ((YamlSequenceNode)((YamlMappingNode)document["spec"])["instructions"]).Cast<YamlMappingNode>()) {
      var opcode = byte.Parse(Text(row, "opcode").AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
      var name = Text(row, "mnemonic");
      byte? bit = char.IsAsciiDigit(name[^1]) ? (byte)(name[^1] - '0') : null;
      var flags = string.Concat(((YamlSequenceNode)row["flags"]).Select(flag => ((YamlScalarNode)flag).Value));
      var cycles = row.Children.ContainsKey("cycles") ? byte.Parse(Text(row, "cycles"), CultureInfo.InvariantCulture) : (byte)0;
      byOpcode[opcode] = new(opcode, Enum.Parse<Mnemonic>(bit is null ? name : name[..^1]), Enum.Parse<AddressingMode>(Text(row, "mode"), true),
        byte.Parse(Text(row, "length"), CultureInfo.InvariantCulture), cycles, flags) {
        BitIndex = bit,
        Reserved = row.Children.ContainsKey("reserved") && Text(row, "reserved") == "true"
      };
    }

    return [.. byOpcode];
  }

  private static string Text(YamlMappingNode row, string key) => ((YamlScalarNode)row[key]).Value!;

}
