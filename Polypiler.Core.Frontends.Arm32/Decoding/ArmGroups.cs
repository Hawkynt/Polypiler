using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

/// <summary>
/// The groups of <c>spec/binary/arm32/instructions.yaml</c>: which group each canonical mnemonic belongs to and
/// whether a group is lifted (<c>semantic</c>) or kept as an opaque instruction (<c>opaque</c>).
/// </summary>
public static class ArmGroups {

  private static readonly (string Name, bool Opaque, string[] Mnemonics)[] _groups = ReadTable();

  private static readonly Dictionary<string, string> _byMnemonic = _groups
    .SelectMany(group => group.Mnemonics.Select(mnemonic => (mnemonic, group.Name)))
    .ToDictionary(pair => pair.mnemonic, pair => pair.Name, StringComparer.Ordinal);

  /// <summary>The names of the groups, in table order.</summary>
  public static IReadOnlyList<string> Names { get; } = [.. _groups.Select(group => group.Name)];

  /// <summary>The group of a canonical mnemonic, or <see langword="null"/> for <see cref="ArmMnemonic.Opaque"/>.</summary>
  /// <param name="mnemonic">The mnemonic.</param>
  /// <returns>The group name.</returns>
  public static string? Of(ArmMnemonic mnemonic) => _byMnemonic.GetValueOrDefault(mnemonic.ToString().ToLowerInvariant());

  /// <summary>Whether the group is kept as an opaque instruction rather than lifted.</summary>
  /// <param name="group">The group name.</param>
  /// <returns><see langword="true"/> for an opaque group.</returns>
  /// <exception cref="ArgumentException">The table has no such group.</exception>
  public static bool IsOpaque(string group) {
    foreach (var entry in _groups)
      if (entry.Name == group)
        return entry.Opaque;
    throw new ArgumentException($"'{group}' is not an A32 instruction group", nameof(group));
  }

  private static (string Name, bool Opaque, string[] Mnemonics)[] ReadTable() {
    using var stream = typeof(ArmGroups).Assembly.GetManifestResourceStream("A32Instructions.yaml")!;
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
