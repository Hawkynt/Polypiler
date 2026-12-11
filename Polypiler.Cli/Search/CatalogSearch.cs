using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Catalog;
using Polypiler.Core.Verification.Gates;

namespace Polypiler.Cli.Search;

/// <summary>
/// The matching and ranking of <c>polypiler search</c> (#636): pure functions of the entries, the query and the
/// options, independent of the machine's culture and of any order but the entries' IDs.
/// </summary>
public static class CatalogSearch {

  /// <summary>The score of a term equal to the normalized ID.</summary>
  public const int IdEqual = 100;

  /// <summary>The score of a term the normalized ID contains.</summary>
  public const int IdContains = 50;

  /// <summary>The score of a term the normalized title contains.</summary>
  public const int TitleContains = 30;

  /// <summary>The score of a term a normalized alias contains.</summary>
  public const int AliasContains = 20;

  /// <summary>The score of a term a normalized tag contains.</summary>
  public const int TagContains = 10;

  /// <summary>The prefix the catalogue documents give a language, <c>LANGUAGES.csharp</c>.</summary>
  private const string LanguagePrefix = "LANGUAGES.";

  /// <summary>Text as it is compared: lower-cased with the invariant culture, every character that is not a letter or a digit removed.</summary>
  /// <param name="text">The text.</param>
  /// <returns><c>"Floyd-Steinberg"</c> gives <c>floydsteinberg</c>.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
  public static string Normalize(string text) {
    ArgumentNullException.ThrowIfNull(text);
    return string.Concat(text.ToLowerInvariant().Where(char.IsLetterOrDigit));
  }

  /// <summary>The terms of a query: split at white space, normalized, empty ones dropped.</summary>
  /// <param name="query">The query.</param>
  /// <returns>The terms, in query order.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
  public static IReadOnlyList<string> Terms(string query) {
    ArgumentNullException.ThrowIfNull(query);
    return [.. query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Normalize).Where(term => term.Length > 0)];
  }

  /// <summary>A language as the catalogue names it, without the prefix of a spec reference: <c>LANGUAGES.csharp</c> gives <c>csharp</c>.</summary>
  /// <param name="language">The language as the catalogue writes it.</param>
  /// <returns>The identifier.</returns>
  public static string Language(string language) {
    ArgumentNullException.ThrowIfNull(language);
    return language.StartsWith(LanguagePrefix, StringComparison.Ordinal) ? language[LanguagePrefix.Length..] : language;
  }

  /// <summary>The target languages of an entry the catalogue records at <c>verified</c> or higher, in the order of its rows, each once.</summary>
  /// <param name="entry">The entry.</param>
  /// <returns>The languages.</returns>
  public static IReadOnlyList<string> Verified(CatalogEntry entry) {
    ArgumentNullException.ThrowIfNull(entry);
    return [.. entry.Targets.Where(target => target.State >= GateState.Verified).Select(target => Language(target.Language)).Distinct(StringComparer.Ordinal)];
  }

  /// <summary>
  /// The entries every term of the query matches, ranked by score descending, then by ID ascending (ordinal), cut to
  /// <paramref name="limit"/>. A term matches a field when the normalized field contains it; its score is that of the
  /// best field: <see cref="IdEqual"/>, <see cref="IdContains"/>, <see cref="TitleContains"/>,
  /// <see cref="AliasContains"/>, <see cref="TagContains"/>.
  /// </summary>
  /// <param name="entries">The catalogue's entries.</param>
  /// <param name="query">The query; a query without a letter or digit matches nothing.</param>
  /// <param name="language">Keep only entries whose source or a verified target is this language; <see langword="null"/> keeps all.</param>
  /// <param name="limit">The most hits, at least 1.</param>
  /// <returns>The hits.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="entries"/> or <paramref name="query"/> is null.</exception>
  /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is less than 1.</exception>
  public static IReadOnlyList<SearchHit> Find(IEnumerable<CatalogEntry> entries, string query, string? language, int limit) {
    ArgumentNullException.ThrowIfNull(entries);
    ArgumentNullException.ThrowIfNull(query);
    ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
    var terms = Terms(query);
    if (terms.Count == 0)
      return [];

    var hits = new List<SearchHit>();
    foreach (var entry in entries) {
      var source = Language(entry.Source.Language);
      var targets = Verified(entry);
      if (language is not null && source != language && !targets.Contains(language))
        continue;

      var score = 0;
      foreach (var term in terms) {
        var best = Score(entry, term);
        if (best == 0) {
          score = -1;
          break;
        }

        score += best;
      }

      if (score > 0)
        hits.Add(new(entry.Id.Value, entry.Title, source, targets, score));
    }

    return [.. hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Id, StringComparer.Ordinal).Take(limit)];
  }

  private static int Score(CatalogEntry entry, string term) {
    var id = Normalize(entry.Id.Value);
    return id == term ? IdEqual
      : id.Contains(term, StringComparison.Ordinal) ? IdContains
      : Normalize(entry.Title).Contains(term, StringComparison.Ordinal) ? TitleContains
      : entry.Aliases.Any(alias => Normalize(alias).Contains(term, StringComparison.Ordinal)) ? AliasContains
      : entry.Tags.Any(tag => Normalize(tag).Contains(term, StringComparison.Ordinal)) ? TagContains
      : 0;
  }

}
