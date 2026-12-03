using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Polypiler.Core.Types;

/// <summary>
/// Reads the registry's data files: <c>spec/types/builtin.yaml</c>, the built-in descriptors that
/// <c>spec/types/type.schema.json</c> describes, and <c>spec/types/aliases.yaml</c>, the names each
/// language gives them. The assembly carries both; <see cref="ReadBuiltins"/> and
/// <see cref="ReadAliases"/> read any text of the same form.
/// </summary>
public static class TypeSpec {

  /// <summary>The only <c>schema</c> both files may declare.</summary>
  public const int Schema = 1;

  private static readonly IDeserializer _deserializer = new DeserializerBuilder()
    .WithNamingConvention(CamelCaseNamingConvention.Instance)
    .Build();

  /// <summary>The descriptors of <c>spec/types/builtin.yaml</c>, in file order.</summary>
  /// <returns>The descriptors.</returns>
  public static IReadOnlyList<TypeDescriptor> Builtins() => ReadBuiltins(Resource("builtin.yaml"));

  /// <summary>The aliases of <c>spec/types/aliases.yaml</c>, in file order.</summary>
  /// <returns>Namespace, name and target of each.</returns>
  public static IReadOnlyList<(string Namespace, string Name, TypeId Target)> Aliases() => ReadAliases(Resource("aliases.yaml"));

  /// <summary>Reads descriptors in the form of <c>spec/types/builtin.yaml</c>.</summary>
  /// <param name="yaml">The text.</param>
  /// <returns>The descriptors, in file order; whether each is valid is <see cref="TypeDescriptor.Problem"/>'s to say.</returns>
  /// <exception cref="InvalidDataException">The text is not of the form.</exception>
  public static IReadOnlyList<TypeDescriptor> ReadBuiltins(string yaml) {
    var file = Read<BuiltinFile>(yaml);
    return [.. (file.Types ?? throw new InvalidDataException("'types' is missing")).Select(type => new TypeDescriptor(
      new(type.Id ?? throw new InvalidDataException("a type has no 'id'")),
      type.Family ?? throw new InvalidDataException($"'{type.Id}' has no 'family'"),
      type.StorageBits ?? throw new InvalidDataException($"'{type.Id}' has no 'storageBits'"),
      type.AlignmentBits ?? throw new InvalidDataException($"'{type.Id}' has no 'alignmentBits'"),
      type.ByteOrderSensitive ?? throw new InvalidDataException($"'{type.Id}' has no 'byteOrderSensitive'"),
      type.Compute ?? throw new InvalidDataException($"'{type.Id}' has no 'compute'"),
      (type.Parameters ?? []).ToImmutableDictionary(StringComparer.Ordinal)))];
  }

  /// <summary>Reads aliases in the form of <c>spec/types/aliases.yaml</c>.</summary>
  /// <param name="yaml">The text.</param>
  /// <returns>Namespace, name and target of each, in file order; whether each is valid is the registry's to say.</returns>
  /// <exception cref="InvalidDataException">The text is not of the form.</exception>
  public static IReadOnlyList<(string Namespace, string Name, TypeId Target)> ReadAliases(string yaml) {
    var file = Read<AliasFile>(yaml);
    return [.. (file.Namespaces ?? throw new InvalidDataException("'namespaces' is missing"))
      .SelectMany(ns => (ns.Value?.Aliases ?? throw new InvalidDataException($"namespace '{ns.Key}' has no 'aliases'"))
        .Select(alias => (ns.Key, alias.Key, new TypeId(alias.Value))))];
  }

  private static T Read<T>(string yaml) where T : class, IVersioned {
    ArgumentNullException.ThrowIfNull(yaml);
    T? file;
    try {
      file = _deserializer.Deserialize<T?>(yaml);
    } catch (YamlDotNet.Core.YamlException exception) {
      throw new InvalidDataException(exception.Message, exception);
    }

    if (file is null)
      throw new InvalidDataException("the file is empty");
    if (file.Schema != Schema)
      throw new InvalidDataException($"schema {file.Schema} is not {Schema}");
    return file;
  }

  private static string Resource(string name) {
    using var stream = typeof(TypeSpec).Assembly.GetManifestResourceStream("Polypiler.Core.Types." + name)!;
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd();
  }

  private interface IVersioned {

    int Schema { get; }

  }

  private sealed class BuiltinFile : IVersioned {

    public int Schema { get; set; }

    public List<BuiltinType>? Types { get; set; }

  }

  private sealed class BuiltinType {

    public string? Id { get; set; }

    public TypeFamily? Family { get; set; }

    public int? StorageBits { get; set; }

    public int? AlignmentBits { get; set; }

    public bool? ByteOrderSensitive { get; set; }

    public ComputeClass? Compute { get; set; }

    public Dictionary<string, string>? Parameters { get; set; }

  }

  private sealed class AliasFile : IVersioned {

    public int Schema { get; set; }

    public Dictionary<string, AliasNamespace?>? Namespaces { get; set; }

  }

  private sealed class AliasNamespace {

    public string? Source { get; set; }

    public Dictionary<string, string>? Aliases { get; set; }

  }

}
