using System;
using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Catalog.Naming;

/// <summary>Whether a selection is one algorithm or the entries of a namespace.</summary>
public enum SelectionKind {

  /// <summary>The selector is the ID of an entry.</summary>
  SingleAlgorithm,

  /// <summary>The selector names a namespace, a level of one, a subtree or the whole catalogue.</summary>
  Namespace

}

/// <summary>What a selector picks from a catalogue.</summary>
/// <param name="Selector">The selector.</param>
/// <param name="Kind">One algorithm or a namespace.</param>
/// <param name="Entries">The entries, sorted ordinally by ID; empty when the selector matches nothing, which is an error the caller reports.</param>
/// <param name="Namespace">The longest category path every selected entry shares, segment by segment; empty when they share none.</param>
public sealed record Selection(Selector Selector, SelectionKind Kind, ImmutableArray<CatalogEntry> Entries, string Namespace) {

  /// <summary>Whether the selector matched no entry.</summary>
  public bool IsEmpty => this.Entries.IsEmpty;

}

/// <summary>
/// Resolves a <see cref="Selector"/> against a <see cref="Catalog"/> (#601). Matching is by whole segments and ordinal:
/// <c>checksum.crc</c> does not select <c>checksum.crc32</c>.
/// </summary>
public static class SelectorResolver {

  /// <summary>The entries a selector picks.</summary>
  /// <param name="catalog">The catalogue.</param>
  /// <param name="selector">The selector.</param>
  /// <returns>The selection; its entries are empty when the selector matches nothing.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is null.</exception>
  /// <exception cref="ArgumentException"><paramref name="selector"/> is the default value.</exception>
  public static Selection Resolve(Catalog catalog, Selector selector) {
    ArgumentNullException.ThrowIfNull(catalog);
    if (selector.Text.Length == 0)
      throw new ArgumentException("the selector is the default value; read one with Selector.TryParse", nameof(selector));

    var path = selector.Path;
    if (selector.Form == SelectorForm.Name && AlgorithmId.TryParse(path, out var id) && catalog.Find(id) is { } entry)
      return new(selector, SelectionKind.SingleAlgorithm, [entry], id.Category);

    var below = path + ".";
    var entries = selector.Form switch {
      SelectorForm.All => catalog.Entries,
      SelectorForm.Children => [.. catalog.Entries.Where(item => item.Id.Category == path)],
      _ => [.. catalog.Entries.Where(item => item.Id.Value.StartsWith(below, StringComparison.Ordinal))]
    };
    return new(selector, SelectionKind.Namespace, entries, Common(entries));
  }

  /// <summary>The longest category path the entries share, segment by segment.</summary>
  private static string Common(ImmutableArray<CatalogEntry> entries) {
    if (entries.IsEmpty)
      return "";

    var common = entries[0].Id.Category.Split('.');
    var length = common.Length;
    foreach (var entry in entries.Skip(1)) {
      var segments = entry.Id.Category.Split('.');
      var shared = 0;
      while (shared < length && shared < segments.Length && segments[shared] == common[shared])
        ++shared;
      length = shared;
    }

    return string.Join('.', common.Take(length));
  }

}
