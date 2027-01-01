using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AsmArm64;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.Frontends.AArch64.Decoding;

/// <summary>
/// The groups of <c>spec/binary/aarch64/instructions.yaml</c>: which group each canonical mnemonic belongs to and
/// whether a group is lifted (<c>semantic</c>) or kept as an opaque instruction (<c>opaque</c>).
/// </summary>
public static class A64Groups {

  private static readonly (string Name, bool Opaque, string[] Mnemonics)[] _groups = ReadTable();

  private static readonly Dictionary<string, string> _byMnemonic = _groups
    .SelectMany(group => group.Mnemonics.Select(mnemonic => (mnemonic, group.Name)))
    .ToDictionary(pair => pair.mnemonic, pair => pair.Name, StringComparer.Ordinal);

  /// <summary>The names of the groups, in table order.</summary>
  public static IReadOnlyList<string> Names { get; } = [.. _groups.Select(group => group.Name)];

  /// <summary>The group of a canonical mnemonic, or <see langword="null"/> for <see cref="A64Mnemonic.Opaque"/>.</summary>
  /// <param name="mnemonic">The mnemonic.</param>
  /// <returns>The group name.</returns>
  public static string? Of(A64Mnemonic mnemonic) => _byMnemonic.GetValueOrDefault(mnemonic.ToString().ToLowerInvariant());

  /// <summary>Whether the group is kept as an opaque instruction rather than lifted.</summary>
  /// <param name="group">The group name.</param>
  /// <returns><see langword="true"/> for an opaque group.</returns>
  /// <exception cref="ArgumentException">The table has no such group.</exception>
  public static bool IsOpaque(string group) {
    foreach (var entry in _groups)
      if (entry.Name == group)
        return entry.Opaque;
    throw new ArgumentException($"'{group}' is not an A64 instruction group", nameof(group));
  }

  /// <summary>
  /// The text of an instruction of an opaque group, by AsmArm64 (BSD-2-Clause), whose tables are generated from
  /// Arm's machine-readable specification; <see langword="null"/> where it has no instruction for the word. Only
  /// the display of instructions that are not lifted comes from there: AsmArm64 accepts words that are not
  /// allocated in the integer classes, which this decoder therefore decodes itself.
  /// </summary>
  /// <param name="word">The instruction word.</param>
  /// <returns>The text, or <see langword="null"/>.</returns>
  public static string? OpaqueText(uint word) {
    var instruction = Arm64Instruction.Decode(word);
    // UDF is allocated only where bits 31:16 are clear, which the decoder reads itself; AsmArm64 also matches it
    // where the reserved SME space has bit 31 set.
    if (instruction.Id == Arm64InstructionId.Invalid || instruction.Mnemonic == Arm64Mnemonic.UDF)
      return null;
    try {
      return instruction.ToString();
    } catch (ArgumentException) {
      // A reserved immediate pattern, which AsmArm64 decodes and only refuses while formatting.
      return null;
    }
  }

  private static (string Name, bool Opaque, string[] Mnemonics)[] ReadTable() {
    using var stream = typeof(A64Groups).Assembly.GetManifestResourceStream("A64Instructions.yaml")!;
    using var reader = new StreamReader(stream);
    var yaml = new YamlStream();
    yaml.Load(reader);
    var spec = (YamlMappingNode)((YamlMappingNode)yaml.Documents.Single().RootNode)["spec"];
    return [.. ((YamlSequenceNode)spec["groups"]).Children.Cast<YamlMappingNode>().Select(group => (
      ((YamlScalarNode)group["name"]).Value!,
      ((YamlScalarNode)group["policy"]).Value == "opaque",
      group.Children.TryGetValue(new YamlScalarNode("mnemonics"), out var node)
        ? ((YamlSequenceNode)node).Children.Cast<YamlScalarNode>().Select(value => value.Value!).ToArray()
        : []))];
  }

}
