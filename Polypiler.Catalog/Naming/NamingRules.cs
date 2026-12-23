using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Catalog.Naming;

/// <summary>
/// The naming rules of a whole catalogue (#601), which <c>polypiler-tooling catalog build</c> holds every built index
/// to and reports as <c>PLY0908</c>: <see cref="NamespaceCollision"/> and <see cref="IdShadowsNamespace"/>.
/// </summary>
public static class NamingRules {

  /// <summary>Two entries whose names are equal, compared without case, in a language of the mapping.</summary>
  public const string NamespaceCollision = "namespace-collision";

  /// <summary>An ID that is also the namespace of another entry.</summary>
  public const string IdShadowsNamespace = "id-shadows-namespace";

  /// <summary>Whether a rule is one of these.</summary>
  /// <param name="rule">The rule.</param>
  /// <returns>Whether its problems are <c>PLY0908</c>.</returns>
  public static bool IsNamingRule(string? rule) => rule is NamespaceCollision or IdShadowsNamespace;

  /// <summary>
  /// The problems of a set of IDs: one per ID that is also a namespace, in ID order, then one per pair of IDs whose
  /// names collide, naming the first language of <see cref="TargetNameMapper.Languages"/> in which they do, under the
  /// default root; pairs in the order of their first ID, then their second.
  /// </summary>
  /// <param name="ids">The IDs.</param>
  /// <returns>The problems; each names the pair's first ID as its entry.</returns>
  /// <exception cref="ArgumentNullException"><paramref name="ids"/> is null.</exception>
  public static ImmutableArray<CatalogProblem> Check(IEnumerable<AlgorithmId> ids) {
    ArgumentNullException.ThrowIfNull(ids);
    var sorted = ids.Distinct().Order().ToList();
    var problems = ImmutableArray.CreateBuilder<CatalogProblem>();
    var namespaces = sorted.SelectMany(id => Enumerable.Range(1, id.Segments.Length - 1).Select(count => string.Join('.', id.Segments.Take(count)))).ToHashSet(StringComparer.Ordinal);
    foreach (var id in sorted)
      if (namespaces.Contains(id.Value))
        problems.Add(new(IdShadowsNamespace, $"'{id}' is both an algorithm and a namespace", id.Value));

    var reported = new HashSet<(AlgorithmId, AlgorithmId)>();
    var pairs = new List<(AlgorithmId First, AlgorithmId Second, string Name, string Language)>();
    foreach (var language in TargetNameMapper.Languages)
      foreach (var group in sorted.GroupBy(id => TargetNameMapper.Map(id, language).Rendered, StringComparer.OrdinalIgnoreCase).Where(group => group.Skip(1).Any())) {
        var members = group.ToList();
        for (var first = 0; first < members.Count; ++first)
          for (var second = first + 1; second < members.Count; ++second)
            if (reported.Add((members[first], members[second])))
              pairs.Add((members[first], members[second], TargetNameMapper.Map(members[first], language).Rendered, language));
      }

    foreach (var (first, second, name, language) in pairs.OrderBy(pair => pair.First).ThenBy(pair => pair.Second))
      problems.Add(new(NamespaceCollision, $"'{first}' and '{second}' both map to '{name}' for {language}", first.Value));
    return problems.ToImmutable();
  }

}
