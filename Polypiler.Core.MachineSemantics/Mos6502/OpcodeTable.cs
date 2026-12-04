using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.MachineSemantics.Mos6502;

/// <summary>One documented opcode of the NMOS 6502.</summary>
/// <param name="Opcode">The opcode byte.</param>
/// <param name="Mnemonic">The mnemonic.</param>
/// <param name="Mode">The addressing mode.</param>
/// <param name="Length">The instruction's length in bytes.</param>
/// <param name="Cycles">The base cycles, without the page-crossing and branch-taken cycles.</param>
/// <param name="Flags">The flags it writes, as their letters in the order of the table (<c>NVZC</c>).</param>
public sealed record OpcodeInfo(byte Opcode, Mnemonic Mnemonic, AddressingMode Mode, byte Length, byte Cycles, string Flags);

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

  /// <summary>The operand bytes a mode carries after the opcode.</summary>
  /// <param name="mode">The mode.</param>
  /// <returns>0, 1 or 2.</returns>
  public static int OperandBytes(AddressingMode mode) => mode switch {
    AddressingMode.Implied or AddressingMode.Accumulator => 0,
    AddressingMode.Absolute or AddressingMode.AbsoluteX or AddressingMode.AbsoluteY or AddressingMode.Indirect => 2,
    _ => 1
  };

  private static YamlMappingNode Read() {
    using var stream = typeof(OpcodeTable).Assembly.GetManifestResourceStream(ResourceName)!;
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

  private static string Text(YamlMappingNode row, string key) => ((YamlScalarNode)row[key]).Value!;

}
