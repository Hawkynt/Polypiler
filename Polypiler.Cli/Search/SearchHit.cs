using System.Collections.Generic;

namespace Polypiler.Cli.Search;

/// <summary>One algorithm <c>polypiler search</c> found (#636).</summary>
/// <param name="Id">The catalogue ID.</param>
/// <param name="Title">The title.</param>
/// <param name="Source">The language of the source that is translated, as a language identifier.</param>
/// <param name="Targets">The target languages the catalogue records at <c>verified</c> or higher, in the order of its rows, each once.</param>
/// <param name="Score">The sum over the query's terms of the best field score.</param>
public sealed record SearchHit(string Id, string Title, string Source, IReadOnlyList<string> Targets, int Score);
