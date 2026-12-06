using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using VerificationVectorFile = Polypiler.Core.Verification.Oracles.VectorFile;

namespace Polypiler.Catalog;

/// <summary>
/// A loaded catalogue (#291): its entries sorted ordinally by ID, the way to their pinned sources and their vectors.
/// Made only by <see cref="CatalogLoader.Load"/>, so every entry it holds broke no model rule.
/// </summary>
public sealed class Catalog {

  /// <summary>The pin table whose repositories are imported under <c>corpus/upstream/</c>, relative to the tree root.</summary>
  public const string CorpusFile = "tooling/corpus/corpus.yaml";

  private readonly Dictionary<AlgorithmId, CatalogEntry> _byId;
  private readonly Lazy<(string Root, ImmutableHashSet<string> Repositories)> _tree;

  internal Catalog(string root, ImmutableArray<CatalogEntry> entries) {
    this.Root = root;
    this.Entries = entries;
    this._byId = entries.ToDictionary(entry => entry.Id);
    this._tree = new(() => Tree(root));
  }

  /// <summary>The catalogue directory, the folder of <c>index.json</c>.</summary>
  public string Root { get; }

  /// <summary>
  /// The root of the tree the catalogue belongs to: the nearest ancestor of <see cref="Root"/> that contains
  /// <see cref="CorpusFile"/>, else the parent of <see cref="Root"/>.
  /// </summary>
  public string TreeRoot => this._tree.Value.Root;

  /// <summary>The entries, sorted ordinally by ID.</summary>
  public ImmutableArray<CatalogEntry> Entries { get; }

  /// <summary>The entry of an ID, or <see langword="null"/>.</summary>
  /// <param name="id">The ID.</param>
  /// <returns>The entry.</returns>
  public CatalogEntry? Find(AlgorithmId id) => this._byId.GetValueOrDefault(id);

  /// <summary>
  /// The local file of an entry's pinned source: <c>corpus/upstream/&lt;owner&gt;/&lt;repo&gt;@&lt;commit&gt;/&lt;path&gt;</c>
  /// under <see cref="TreeRoot"/> when <see cref="CorpusFile"/> lists the repository, else <c>&lt;path&gt;</c> under it.
  /// Every variant shares the entry's source. Nothing is fetched; the caller reports <c>PLY0025</c> for a missing file.
  /// </summary>
  /// <param name="entry">The entry.</param>
  /// <param name="variant">A variant of the entry, or <see langword="null"/>.</param>
  /// <returns>The full path, or <see langword="null"/> when the file does not exist.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
  /// <exception cref="ArgumentException">The entry has no variant of that name.</exception>
  public string? ResolveSource(CatalogEntry entry, string? variant = null) {
    ArgumentNullException.ThrowIfNull(entry);
    if (variant is not null && !entry.Variants.Any(item => item.Name == variant))
      throw new ArgumentException($"entry '{entry.Id}' has no variant '{variant}'", nameof(variant));

    var (root, repositories) = this._tree.Value;
    var source = entry.Source;
    var file = repositories.Contains(source.Repository)
      ? InDirectory(root, $"corpus/upstream/{source.Repository}@{source.Commit}/{source.Path}")
      : InDirectory(root, source.Path);
    return File.Exists(file) ? file : null;
  }

  /// <summary>Every vector of an entry: the inline ones, then those of its vector sets, read from their files now.</summary>
  /// <param name="entry">The entry.</param>
  /// <returns>The vectors.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
  /// <exception cref="IOException">A vector set file has gone since the catalogue was loaded.</exception>
  public ImmutableArray<TestVector> Vectors(CatalogEntry entry) {
    ArgumentNullException.ThrowIfNull(entry);
    var vectors = entry.Vectors.ToBuilder();
    foreach (var set in entry.VectorSets)
      foreach (var vector in VerificationVectorFile.Load(InDirectory(this.Root, set.File)).Vectors)
        vectors.Add(new(set.Export, vector.Input, vector.Expected ?? [], set.Origin, set.Reference));
    return vectors.ToImmutable();
  }

  /// <summary>A path written with <c>/</c> separators, under a directory.</summary>
  internal static string InDirectory(string directory, string relative) => Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));

  private static (string Root, ImmutableHashSet<string> Repositories) Tree(string catalogue) {
    for (var directory = new DirectoryInfo(catalogue); directory is not null; directory = directory.Parent) {
      var corpus = InDirectory(directory.FullName, CorpusFile);
      if (File.Exists(corpus))
        return (directory.FullName, Repositories(corpus));
    }

    return (Path.GetFullPath(Path.Combine(catalogue, "..")), []);
  }

  /// <summary>The <c>name</c>s of the <c>repositories</c> of a pin table; none when it cannot be read as one.</summary>
  private static ImmutableHashSet<string> Repositories(string file) {
    var yaml = new YamlStream();
    try {
      using var reader = File.OpenText(file);
      yaml.Load(reader);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or YamlException) {
      return [];
    }

    return yaml.Documents.Count == 1 && yaml.Documents[0].RootNode is YamlMappingNode root
      && root.Children.TryGetValue(new YamlScalarNode("repositories"), out var list) && list is YamlSequenceNode repositories
      ? [.. repositories.OfType<YamlMappingNode>()
          .Select(repository => repository.Children.TryGetValue(new YamlScalarNode("name"), out var name) ? (name as YamlScalarNode)?.Value : null)
          .OfType<string>()]
      : [];
  }

}
