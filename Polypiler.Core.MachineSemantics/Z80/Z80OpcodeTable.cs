using System;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.MachineSemantics.Z80;

/// <summary>One row of the Z80 instruction table.</summary>
/// <param name="Opcode">The opcode bytes, prefixes included; for <c>DD CB</c> and <c>FD CB</c> without the displacement, which precedes the last of them.</param>
/// <param name="Mnemonic">The mnemonic, an undocumented one such as <c>SLL</c> included.</param>
/// <param name="Operands">The operands in Zilog syntax with the placeholders <c>n</c>, <c>nn</c>, <c>(nn)</c>, <c>(n)</c>, <c>d</c> and <c>e</c>; empty for none.</param>
/// <param name="Mode">The mode, which says the bytes after the opcode: <c>implied</c>, <c>immediate</c>, <c>immediateExtended</c>, <c>relative</c>, <c>indexed</c> or <c>indexedImmediate</c>.</param>
/// <param name="Length">The instruction's length in bytes.</param>
/// <param name="Flags">The flags it affects; empty for an undocumented row, whose flags the table does not state.</param>
/// <param name="Documented">Whether Zilog's UM0080 documents it.</param>
public sealed record Z80OpcodeInfo(ImmutableArray<byte> Opcode, string Mnemonic, string Operands, string Mode, int Length, ImmutableArray<string> Flags, bool Documented) {

  /// <summary>The operand templates of a documented row; empty for an undocumented one.</summary>
  internal ImmutableArray<Z80OperandSlot> Slots { get; init; } = [];

  /// <summary>The documented mnemonic.</summary>
  internal Z80Mnemonic Decoded { get; init; }

}

/// <summary>What fills an operand of a row: a fixed operand, or bytes of the encoding.</summary>
internal enum Z80SlotKind { Fixed, Immediate8, Immediate16, Absolute, Port, Relative, Indexed }

/// <summary>An operand template of a row.</summary>
/// <param name="Kind">What fills it.</param>
/// <param name="Fixed">The operand of a <see cref="Z80SlotKind.Fixed"/> slot.</param>
/// <param name="Index">The index register of an <see cref="Z80SlotKind.Indexed"/> slot.</param>
internal sealed record Z80OperandSlot(Z80SlotKind Kind, Z80Operand? Fixed = null, Z80IndexRegister Index = Z80IndexRegister.IX);

/// <summary>
/// The Z80 instruction table (#1052), read from <c>spec/binary/z80/instructions.yaml</c>, which the build embeds in
/// this assembly: the documented rows of the unprefixed, <c>CB</c>, <c>ED</c>, <c>DD</c>, <c>FD</c>, <c>DD CB</c> and
/// <c>FD CB</c> tables, and the undocumented rows the decoder refuses by name.
/// </summary>
public static class Z80OpcodeTable {

  // The logical name of the embedded table.
  private const string ResourceName = "Polypiler.Core.MachineSemantics.Z80.instructions.yaml";

  private static readonly FrozenSet<string> _conditions = FrozenSet.Create(StringComparer.Ordinal, "NZ", "Z", "NC", "C", "PO", "PE", "P", "M");

  private static readonly FrozenSet<string> _pairs = FrozenSet.Create(StringComparer.Ordinal, "AF", "AF'", "BC", "DE", "HL", "SP", "IX", "IY");

  private static readonly FrozenSet<string> _registers = FrozenSet.Create(StringComparer.Ordinal, "A", "B", "C", "D", "E", "H", "L", "I", "R");

  private static readonly Lazy<(ImmutableArray<Z80OpcodeInfo> Rows, FrozenDictionary<int, Z80OpcodeInfo> ByKey)> _table = new(() => Build(Read()));

  /// <summary>Every row in the order of the table.</summary>
  public static ImmutableArray<Z80OpcodeInfo> Rows => _table.Value.Rows;

  /// <summary>The rows Zilog documents, in the order of the table.</summary>
  public static ImmutableArray<Z80OpcodeInfo> Documented => [.. Rows.Where(row => row.Documented)];

  /// <summary>The row of an opcode, or <see langword="null"/> when the table has none.</summary>
  /// <param name="opcode">The opcode bytes as <see cref="Z80OpcodeInfo.Opcode"/> gives them, 1 to 3.</param>
  /// <returns>The row.</returns>
  public static Z80OpcodeInfo? Lookup(params ReadOnlySpan<byte> opcode) => _table.Value.ByKey.TryGetValue(Key(opcode), out var row) ? row : null;

  private static int Key(ReadOnlySpan<byte> opcode) {
    var key = 0;
    foreach (var value in opcode)
      key = key << 8 | value;
    return key;
  }

  private static YamlMappingNode Read() {
    using var stream = typeof(Z80OpcodeTable).Assembly.GetManifestResourceStream(ResourceName)!;
    using var reader = new StreamReader(stream);
    var yaml = new YamlStream();
    yaml.Load(reader);
    return (YamlMappingNode)yaml.Documents[0].RootNode;
  }

  private static (ImmutableArray<Z80OpcodeInfo>, FrozenDictionary<int, Z80OpcodeInfo>) Build(YamlMappingNode document) {
    var rows = ((YamlSequenceNode)((YamlMappingNode)document["spec"])["instructions"]).Cast<YamlMappingNode>().Select(Row).ToImmutableArray();
    return (rows, rows.ToFrozenDictionary(row => Key(row.Opcode.AsSpan())));
  }

  private static Z80OpcodeInfo Row(YamlMappingNode row) {
    var mnemonic = Text(row, "mnemonic");
    var operands = Text(row, "operands");
    var documented = Text(row, "documented") == "true";
    var info = new Z80OpcodeInfo([.. Convert.FromHexString(Text(row, "opcode").AsSpan(2))], mnemonic, operands, Text(row, "mode"),
      int.Parse(Text(row, "length"), CultureInfo.InvariantCulture), [.. ((YamlSequenceNode)row["flags"]).Select(flag => ((YamlScalarNode)flag).Value!)], documented);
    return documented
      ? info with { Decoded = Enum.Parse<Z80Mnemonic>(mnemonic), Slots = [.. operands.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(token => Slot(mnemonic, token))] }
      : info;
  }

  /// <summary>The template of one operand of a documented row in the table's syntax.</summary>
  private static Z80OperandSlot Slot(string mnemonic, string token) => token switch {
    "n" => new(Z80SlotKind.Immediate8),
    "nn" => new(Z80SlotKind.Immediate16),
    "(nn)" => new(Z80SlotKind.Absolute),
    "(n)" => new(Z80SlotKind.Port),
    "e" => new(Z80SlotKind.Relative),
    "(C)" => new(Z80SlotKind.Fixed, new Z80Operand.PortC()),
    "(IX+d)" => new(Z80SlotKind.Indexed, Index: Z80IndexRegister.IX),
    "(IY+d)" => new(Z80SlotKind.Indexed, Index: Z80IndexRegister.IY),
    _ when token.StartsWith('(') => new(Z80SlotKind.Fixed, new Z80Operand.MemReg16(token[1..^1])),
    _ when mnemonic is "JP" or "JR" or "CALL" or "RET" && _conditions.Contains(token) => new(Z80SlotKind.Fixed, new Z80Operand.Condition(token)),
    _ when _pairs.Contains(token) => new(Z80SlotKind.Fixed, new Z80Operand.Reg16(token)),
    _ when _registers.Contains(token) => new(Z80SlotKind.Fixed, new Z80Operand.Reg8(token)),
    _ when token.StartsWith('$') => new(Z80SlotKind.Fixed, new Z80Operand.RstVector(byte.Parse(token.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture))),
    _ => new(Z80SlotKind.Fixed, mnemonic == "IM" ? new Z80Operand.InterruptMode(int.Parse(token, CultureInfo.InvariantCulture)) : new Z80Operand.BitIndex(int.Parse(token, CultureInfo.InvariantCulture)))
  };

  private static string Text(YamlMappingNode row, string key) => ((YamlScalarNode)row[key]).Value!;

}
