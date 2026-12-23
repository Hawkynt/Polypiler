using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Polypiler.Catalog.Naming;

/// <summary>A catalogue ID or namespace as a target language names it.</summary>
/// <param name="Segments">The rendered segments, the root first when there is one.</param>
/// <param name="Rendered">The segments joined the language's way, <c>Hawkynt.FileFormats.Images</c>.</param>
public sealed record TargetName(ImmutableArray<string> Segments, string Rendered) {

  /// <inheritdoc/>
  public bool Equals(TargetName? other)
    => other is not null && this.Rendered == other.Rendered && this.Segments.SequenceEqual(other.Segments);

  /// <inheritdoc/>
  public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(this.Rendered);

  /// <inheritdoc/>
  public override string ToString() => this.Rendered;

}

/// <summary>
/// The one rule that turns a catalogue ID into the namespace, module or unit name of a target language (#601,
/// <c>docs/catalog/naming.md</c>). Each segment is split at <c>-</c> into words; the words are cased and joined the
/// language's way; a segment whose first word starts with a digit is prefixed with <c>N</c>, <c>n</c> or <c>N</c>; a
/// segment that is a reserved word of the language (<see cref="ReservedWords"/>) gets the suffix <c>_</c>. The result
/// is a pure function of the ID, the language and the root.
/// </summary>
public static class TargetNameMapper {

  /// <summary>The root segment when none is given.</summary>
  public const string DefaultRoot = "Hawkynt";

  private enum Casing { Pascal, Lower, Upper }

  private sealed record Style(Casing Casing, string WordJoin, string SegmentJoin, string RootPrefix = "");

  private static readonly Style _pascalDotted = new(Casing.Pascal, "", ".");
  private static readonly Style _lowerDotted = new(Casing.Lower, "", ".");
  private static readonly Style _snakeScoped = new(Casing.Lower, "_", "::");
  private static readonly Style _pascalScoped = new(Casing.Pascal, "", "::");
  private static readonly Style _kebabPath = new(Casing.Lower, "-", "/", "@");
  private static readonly Style _upperJoined = new(Casing.Upper, "", "_");

  /// <summary>The languages in the order of the mapping table; the collision rule names the first in which a pair collides.</summary>
  private static readonly (string Language, Style Style)[] _table = [
    ("csharp", _pascalDotted),
    ("visualbasic", _pascalDotted),
    ("java", _lowerDotted),
    ("kotlin", _lowerDotted),
    ("rust", _snakeScoped),
    ("python", new(Casing.Lower, "_", ".")),
    ("perl", _pascalScoped),
    ("ruby", _pascalScoped),
    ("php", new(Casing.Pascal, "", "\\")),
    ("javascript", _kebabPath),
    ("typescript", _kebabPath),
    ("go", new(Casing.Lower, "", "/")),
    ("c", new(Casing.Lower, "_", "_")),
    ("cpp", _snakeScoped),
    ("delphi", _pascalDotted),
    ("powerbasic", _upperJoined),
    ("freebasic", _upperJoined)
  ];

  private static readonly Dictionary<string, Style> _byLanguage = _table.ToDictionary(row => row.Language, row => row.Style, StringComparer.Ordinal);

  /// <summary>The languages a name is mapped for, in the order of the mapping table.</summary>
  public static ImmutableArray<string> Languages { get; } = [.. _table.Select(row => row.Language)];

  /// <summary>Whether a language is one of <see cref="Languages"/>.</summary>
  /// <param name="language">The language.</param>
  /// <returns>Whether it is mapped for.</returns>
  public static bool IsLanguage([NotNullWhen(true)] string? language) => language is not null && _byLanguage.ContainsKey(language);

  /// <summary>Whether a text is a root: empty, or an ASCII letter followed by ASCII letters and digits.</summary>
  /// <param name="root">The text.</param>
  /// <returns>Whether it can be the root segment.</returns>
  public static bool IsRoot([NotNullWhen(true)] string? root)
    => root is not null && (root.Length == 0 || (char.IsAsciiLetter(root[0]) && root.All(char.IsAsciiLetterOrDigit)));

  /// <summary>The name of an algorithm in a language.</summary>
  /// <param name="id">The ID.</param>
  /// <param name="language">One of <see cref="Languages"/>.</param>
  /// <param name="root">The root segment, empty for none; see <see cref="IsRoot"/>.</param>
  /// <returns>The name.</returns>
  /// <exception cref="ArgumentException">The ID is the default value, the language is unknown or the root is not one.</exception>
  public static TargetName Map(AlgorithmId id, string language, string root = DefaultRoot) {
    if (id.Value.Length == 0)
      throw new ArgumentException("the ID is the default value", nameof(id));
    return Render(id.Segments, language, root);
  }

  /// <summary>The name of a namespace, a category path such as <c>file-formats.images</c>, in a language.</summary>
  /// <param name="categoryPath">The path: empty, or segments of a lower-case letter or a digit followed by lower-case letters, digits and <c>-</c>, joined by <c>.</c>.</param>
  /// <param name="language">One of <see cref="Languages"/>.</param>
  /// <param name="root">The root segment, empty for none; see <see cref="IsRoot"/>.</param>
  /// <returns>The name; for an empty path and an empty root its segments are none and it renders empty.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="categoryPath"/> is null.</exception>
  /// <exception cref="ArgumentException">The path is no category path, the language is unknown or the root is not one.</exception>
  public static TargetName MapNamespace(string categoryPath, string language, string root = DefaultRoot) {
    ArgumentNullException.ThrowIfNull(categoryPath);
    var segments = categoryPath.Length == 0 ? [] : categoryPath.Split('.');
    if (segments.Any(segment => segment.Length == 0 || !char.IsAsciiLetterLower(segment[0]) && !char.IsAsciiDigit(segment[0])
        || segment.Any(character => !char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character) && character != '-')))
      throw new ArgumentException($"'{categoryPath}' is no category path: segments of [a-z0-9][a-z0-9-]* joined by '.'", nameof(categoryPath));
    return Render(segments, language, root);
  }

  private static TargetName Render(IReadOnlyList<string> segments, string language, string root) {
    ArgumentNullException.ThrowIfNull(language);
    ArgumentNullException.ThrowIfNull(root);
    if (!_byLanguage.TryGetValue(language, out var style))
      throw new ArgumentException($"'{language}' is no language of the mapping: {string.Join(", ", Languages)}", nameof(language));
    if (!IsRoot(root))
      throw new ArgumentException($"'{root}' is no root: empty, or an ASCII letter followed by ASCII letters and digits", nameof(root));

    var rendered = new List<string>(segments.Count + 1);
    if (root.Length > 0)
      rendered.Add(style.RootPrefix + Reserve(language, Case(style.Casing, root, true)));
    foreach (var segment in segments)
      rendered.Add(Reserve(language, Segment(style, segment)));
    return new([.. rendered], string.Join(style.SegmentJoin, rendered));
  }

  private static string Segment(Style style, string segment) {
    var words = segment.Split('-', StringSplitOptions.RemoveEmptyEntries);
    var text = string.Join(style.WordJoin, words.Select(word => Case(style.Casing, word, false)));
    return char.IsAsciiDigit(text[0]) ? (style.Casing == Casing.Lower ? "n" : "N") + text : text;
  }

  /// <summary>A word in a casing; a root keeps its own spelling after the first letter in Pascal casing.</summary>
  private static string Case(Casing casing, string word, bool root) => casing switch {
    Casing.Lower => word.ToLowerInvariant(),
    Casing.Upper => word.ToUpperInvariant(),
    _ => char.ToUpperInvariant(word[0]) + (root ? word[1..] : word[1..].ToLowerInvariant())
  };

  private static string Reserve(string language, string segment) => ReservedWords.Embedded.IsReserved(language, segment) ? segment + "_" : segment;

}
