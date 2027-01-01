using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace InstructionDescriptions;

/// <summary>One row of the encoding table: what option 3 describes.</summary>
internal sealed record Encoding(byte Opcode, string Mnemonic, string Mode, int Length, int? Cycles, string Flags, bool Documented);

/// <summary>
/// An ISA description as option 2 of #2225 reads it: the encoding table of
/// <c>spec/binary/&lt;isa&gt;/instructions.yaml</c> (option 3 alone) plus, when given, the semantics file
/// with the effective address of every mode and the meaning of every mnemonic.
/// </summary>
internal sealed class Description {

  public required IReadOnlyList<Encoding> Rows { get; init; }

  public required IReadOnlyDictionary<string, int> OperandBytes { get; init; }

  public IReadOnlyDictionary<string, string> ModeAddress { get; init; } = new Dictionary<string, string>();

  public IReadOnlyDictionary<string, string> ModeValue { get; init; } = new Dictionary<string, string>();

  public IReadOnlyDictionary<string, string> Semantics { get; init; } = new Dictionary<string, string>();

  public IReadOnlyDictionary<string, string> Macros { get; init; } = new Dictionary<string, string>();

  public static Description Load(string encodings, string? semantics) {
    var spec = (YamlMappingNode)((YamlMappingNode)Read(encodings))["spec"];
    var bytes = ((YamlSequenceNode)spec["modes"]).Cast<YamlMappingNode>()
      .ToDictionary(mode => Text(mode, "name"), mode => int.Parse(Text(mode, "operandBytes"), CultureInfo.InvariantCulture), StringComparer.Ordinal);
    var rows = ((YamlSequenceNode)spec["instructions"]).Cast<YamlMappingNode>().Select(row => new Encoding(
      byte.Parse(Text(row, "opcode").AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
      Text(row, "mnemonic"), Text(row, "mode"), int.Parse(Text(row, "length"), CultureInfo.InvariantCulture),
      row.Children.ContainsKey("cycles") ? int.Parse(Text(row, "cycles"), CultureInfo.InvariantCulture) : null,
      string.Concat(((YamlSequenceNode)row["flags"]).Select(flag => ((YamlScalarNode)flag).Value)),
      Text(row, "documented") == "true")).ToList();
    if (semantics is null)
      return new() { Rows = rows, OperandBytes = bytes };

    var document = (YamlMappingNode)Read(semantics);
    var modes = (YamlMappingNode)document["modes"];
    return new() {
      Rows = rows,
      OperandBytes = bytes,
      ModeAddress = Map(modes, "ea"),
      ModeValue = Map(modes, "value"),
      Semantics = ((YamlMappingNode)document["semantics"]).ToDictionary(pair => ((YamlScalarNode)pair.Key).Value!, pair => ((YamlScalarNode)pair.Value).Value ?? "", StringComparer.Ordinal),
      Macros = ((YamlMappingNode)document["macros"]).ToDictionary(pair => ((YamlScalarNode)pair.Key).Value!, pair => ((YamlScalarNode)pair.Value).Value!, StringComparer.Ordinal)
    };
  }

  private static Dictionary<string, string> Map(YamlMappingNode modes, string key)
    => modes.Where(pair => ((YamlMappingNode)pair.Value).Children.ContainsKey(key))
      .ToDictionary(pair => ((YamlScalarNode)pair.Key).Value!, pair => Text((YamlMappingNode)pair.Value, key), StringComparer.Ordinal);

  private static YamlNode Read(string path) {
    using var reader = new StreamReader(path);
    var yaml = new YamlStream();
    yaml.Load(reader);
    return yaml.Documents[0].RootNode;
  }

  private static string Text(YamlMappingNode row, string key) => ((YamlScalarNode)row[key]).Value!;

}

/// <summary>A decoded instruction of the generated decoder.</summary>
internal readonly record struct Decoded(ushort Address, Encoding Row, ushort Operand, ushort? Target) {

  public ushort Next => (ushort)(this.Address + this.Row.Length);

}

/// <summary>The decoder and the encoder generated from the encoding table alone (option 3).</summary>
internal sealed class TableCodec(Description description) {

  private readonly Encoding?[] _byOpcode = Index(description);

  private readonly Dictionary<(string, string), Encoding> _byPair = description.Rows.Where(row => row.Documented).ToDictionary(row => (row.Mnemonic, row.Mode));

  private static Encoding?[] Index(Description description) {
    var table = new Encoding?[256];
    foreach (var row in description.Rows.Where(row => row.Documented))
      table[row.Opcode] = row;
    return table;
  }

  /// <summary>Decodes the instruction at an address; null for an undocumented opcode or missing bytes.</summary>
  public Decoded? Decode(Func<ushort, byte?> memory, ushort address) {
    if (memory(address) is not { } opcode || this._byOpcode[opcode] is not { } row)
      return null;

    var operand = 0;
    for (var index = 1; index < row.Length; index++) {
      if (memory((ushort)(address + index)) is not { } value)
        return null;
      operand |= value << (8 * (index - 1));
    }

    ushort? target = row.Mode == "relative" ? (ushort)(address + row.Length + (sbyte)operand) : null;
    return new(address, row, (ushort)operand, target);
  }

  /// <summary>Encodes a mnemonic in a mode with its operand; null when the ISA has no such instruction or the operand does not fit.</summary>
  public byte[]? Encode(string mnemonic, string mode, int operand) {
    if (!this._byPair.TryGetValue((mnemonic, mode), out var row))
      return null;
    var bytes = description.OperandBytes[mode];
    if (operand < 0 || operand >= 1 << (8 * bytes) && bytes > 0 || bytes == 0 && operand != 0)
      return null;

    var encoded = new byte[1 + bytes];
    encoded[0] = row.Opcode;
    for (var index = 0; index < bytes; index++)
      encoded[1 + index] = (byte)(operand >> (8 * index));
    return encoded;
  }

}
