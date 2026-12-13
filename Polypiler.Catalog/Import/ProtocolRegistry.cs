using System;
using System.Collections.Frozen;
using System.IO;
using System.Linq;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Polypiler.Catalog.Import;

/// <summary>
/// The registered vector protocols, <c>tooling/catalog/protocols.yaml</c> (#600): how a vector block's values are
/// applied. <see cref="Direct"/> is always registered; an import issue that introduces another protocol adds it with
/// its description and its binding rows. A block naming an unregistered protocol is <c>PLY0903</c>.
/// </summary>
public sealed class ProtocolRegistry {

  /// <summary>The file, relative to the tree root.</summary>
  public const string FilePath = "tooling/catalog/protocols.yaml";

  /// <summary>One call, the arguments in and the result out.</summary>
  public const string Direct = "direct";

  private readonly FrozenSet<string> _names;

  private ProtocolRegistry(FrozenSet<string> names) => this._names = names;

  /// <summary>The registry of <see cref="Direct"/> alone, for a tree without the file.</summary>
  public static ProtocolRegistry DirectOnly { get; } = new(new[] { Direct }.ToFrozenSet(StringComparer.Ordinal));

  /// <summary>Whether a protocol is registered.</summary>
  /// <param name="name">The name.</param>
  /// <returns>Whether a block may name it.</returns>
  public bool IsRegistered(string name) => this._names.Contains(name);

  /// <summary>Reads the registry of a tree; <see cref="DirectOnly"/> when the file does not exist.</summary>
  /// <param name="treeRoot">The tree root.</param>
  /// <returns>The registry.</returns>
  /// <exception cref="FormatException">The file is not a registry.</exception>
  public static ProtocolRegistry Load(string treeRoot) {
    var file = Path.Combine(treeRoot, FilePath.Replace('/', Path.DirectorySeparatorChar));
    return File.Exists(file) ? Parse(File.ReadAllText(file)) : DirectOnly;
  }

  /// <summary>Reads a registry: <c>schema: 1</c>, <c>protocols</c> as a list of <c>{name, description}</c>, <c>bindings</c> as a list of <c>{id, export, protocol}</c>.</summary>
  /// <param name="text">Its text.</param>
  /// <returns>The registry.</returns>
  /// <exception cref="FormatException">The text is not a registry.</exception>
  public static ProtocolRegistry Parse(string text) {
    var yaml = new YamlStream();
    try {
      yaml.Load(new StringReader(text));
    } catch (YamlException exception) {
      throw new FormatException($"{FilePath}: not YAML: {exception.Message}", exception);
    }

    if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root
      || !root.Children.TryGetValue(new YamlScalarNode("protocols"), out var node) || node is not YamlSequenceNode protocols
      || protocols.Children.Any(item => item is not YamlMappingNode protocol || Name(protocol) is null))
      throw new FormatException($"{FilePath}: expected 'protocols' as a list of {{name, description}}");

    var names = protocols.Children.Select(item => Name((YamlMappingNode)item)!).Append(Direct).ToFrozenSet(StringComparer.Ordinal);
    return new(names);
  }

  private static string? Name(YamlMappingNode protocol)
    => protocol.Children.TryGetValue(new YamlScalarNode("name"), out var name) && name is YamlScalarNode { Value.Length: > 0 } scalar ? scalar.Value : null;

}
