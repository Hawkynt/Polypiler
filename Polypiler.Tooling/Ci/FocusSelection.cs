using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Polypiler.Tooling.Ci;

/// <summary>What <see cref="FocusSelection.Select"/> chose: the filter, the terms it ORs together and what it left out.</summary>
/// <param name="Filter">The <c>dotnet test --filter</c> expression.</param>
/// <param name="Terms">The terms that select tests, in order: those of the changed paths, then the <c>Layer.&lt;x&gt;</c> categories, then the structural terms.</param>
/// <param name="Notices">What was left out and why: a changed project without a test folder, a layer whose toolchains are missing.</param>
public sealed record FocusResult(string Filter, IReadOnlyList<string> Terms, IReadOnlyList<string> Notices);

/// <summary>
/// The focused test selection of a change, the local tier of the test model (CONTRIBUTING.md, "The three
/// tiers"): the tests of the areas the changed paths belong to, the <c>Layer.&lt;x&gt;</c> categories of the
/// layers the paths select, and the structural terms of the layers whose push setting is
/// <see cref="CiPush.Focus"/> - the cheap checks of module rules, documents, golden files and generated
/// catalogues that break a train when nobody ran them. The slow categories of those areas are included;
/// only <c>Sweep</c> and <c>UnderLoad</c>, which have runners of their own, are left out.
/// <list type="bullet">
/// <item>A file of a test project selects the namespace of its folder, or its class for a file at the project root.</item>
/// <item>A source project <c>Polypiler.[Core.]&lt;A&gt;.&lt;B&gt;</c> selects, in each test project, the folder <c>&lt;A&gt;/&lt;B&gt;</c>, or every folder named <c>&lt;B&gt;</c> when there is none.</item>
/// <item>A feature file of <c>tests/features</c> selects the class Reqnroll generates for it.</item>
/// <item>A file of <c>tests/fixtures/&lt;name&gt;</c> selects every test folder named <c>&lt;name&gt;</c>, case ignored.</item>
/// </list>
/// </summary>
public static partial class FocusSelection {

  /// <summary>The test project of the unit tests.</summary>
  public const string UnitProject = "Polypiler.Tests";

  /// <summary>The test project of the acceptance tests.</summary>
  public const string AcceptanceProject = "Polypiler.Tests.Acceptance";

  /// <summary>The layer every test without a <c>Layer.&lt;x&gt;</c> category belongs to.</summary>
  public const string CoreLayer = "core";

  /// <summary>The categories that have jobs of their own and stay out of every focused selection.</summary>
  public const string Exclusions = "TestCategory!=Sweep&TestCategory!=UnderLoad";

  private const string NameTerm = "FullyQualifiedName~";

  private const string FeaturesFolder = "tests/features/";

  private const string FixturesFolder = "tests/fixtures/";

  private const string FeatureNamespace = AcceptanceProject + ".Features";

  private static readonly string[] _testProjects = [UnitProject, AcceptanceProject];

  /// <summary>Chooses the focused selection of a change.</summary>
  /// <param name="root">The repository root.</param>
  /// <param name="changed">The changed paths, relative to the root; blank lines are ignored, <c>\</c> counts as <c>/</c>.</param>
  /// <param name="layers">The layers of the repository.</param>
  /// <param name="layer">Restricts the selection to the tests of one layer, as its job runs them, and selects no other layer; <see langword="null"/> for all.</param>
  /// <param name="available">Whether a toolchain of the lock is usable here; asked only for the toolchains of a selected layer, never when <paramref name="layer"/> is given.</param>
  /// <returns>The filter, its terms and the notices.</returns>
  public static FocusResult Select(string root, IEnumerable<string> changed, IReadOnlyList<CiLayer> layers, string? layer, Func<string, bool> available) {
    ArgumentNullException.ThrowIfNull(root);
    ArgumentNullException.ThrowIfNull(changed);
    ArgumentNullException.ThrowIfNull(layers);
    ArgumentNullException.ThrowIfNull(available);
    var paths = changed.Select(path => path.Trim().Replace('\\', '/')).Where(path => path.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
    var terms = new List<string>();
    var notices = new List<string>();
    var folders = _testProjects.ToDictionary(project => project, project => Folders(root, project), StringComparer.Ordinal);
    foreach (var path in paths)
      foreach (var name in Namespaces(root, path, folders, notices))
        AddTerm(terms, $"FullyQualifiedName~{name}");

    var excluded = new List<string>();
    if (layer is null) {
      foreach (var selected in layers.Where(candidate => candidate.Push != CiPush.Focus && candidate.SelectsOnPush(paths))) {
        var missing = selected.Toolchains.Where(key => key != CiAudit.BaseToolchain && !available(key)).ToArray();
        if (missing.Length == 0) {
          AddTerm(terms, $"TestCategory={TestEntry.LayerPrefix}{selected.Name}");
          continue;
        }

        excluded.Add($"TestCategory!={TestEntry.LayerPrefix}{selected.Name}");
        notices.Add($"layer '{selected.Name}' skipped: toolchain {string.Join(", ", missing.Select(key => $"'{key}'"))} not found here at its pinned version; the push tier runs it");
      }
    }

    foreach (var focus in layers.Where(candidate => candidate.Push == CiPush.Focus && (layer is null || candidate.Name == layer)))
      foreach (var term in focus.Focus)
        AddTerm(terms, term);

    if (paths.Length == 0)
      notices.Add("no changed paths: the structural tests only");

    // A namespace term makes every term below that namespace redundant: Polypiler.Tests.Tooling. holds Polypiler.Tests.Tooling.Ci.
    var namespaces = terms.Where(term => term.StartsWith(NameTerm, StringComparison.Ordinal) && term.EndsWith('.')).ToArray();
    terms.RemoveAll(term => namespaces.Any(name => term != name && term.StartsWith(name, StringComparison.Ordinal)));

    var filter = new StringBuilder();
    filter.Append(terms.Count == 0 ? "FullyQualifiedName=none" : $"({string.Join("|", terms)})");
    if (layer is not null)
      filter.Append(layer == CoreLayer ? $"&(TestCategory!~{TestEntry.LayerPrefix}|TestCategory={TestEntry.LayerPrefix}{CoreLayer})" : $"&TestCategory={TestEntry.LayerPrefix}{layer}");
    filter.Append('&').Append(Exclusions);
    foreach (var exclusion in excluded)
      filter.Append('&').Append(exclusion);
    return new(filter.ToString(), terms, [.. notices.Distinct(StringComparer.Ordinal)]);
  }

  /// <summary>
  /// The class Reqnroll generates for a feature with a title: every word capitalised and joined, <c>-</c>
  /// and <c>.</c> written as <c>_</c> before a capital, <c>/</c>, <c>&amp;</c> and parentheses separating
  /// words, every other character that is no letter, digit or <c>_</c> dropped, and <c>Feature</c> appended.
  /// It agrees with the classes Reqnroll generated for all 278 feature files of the repository.
  /// </summary>
  /// <param name="title">The text after <c>Feature:</c>.</param>
  /// <returns>The class name.</returns>
  public static string FeatureClass(string title) {
    ArgumentNullException.ThrowIfNull(title);
    var name = new StringBuilder();
    var capital = true;
    foreach (var character in title) {
      if (character is '-' or '.') {
        name.Append('_');
        capital = true;
      } else if (char.IsWhiteSpace(character) || character is '/' or '&' or '(' or ')') {
        capital = true;
      } else if (char.IsLetterOrDigit(character) || character == '_') {
        name.Append(capital ? char.ToUpperInvariant(character) : character);
        capital = false;
      }
    }

    return name.Append("Feature").ToString();
  }

  private static void AddTerm(List<string> terms, string term) {
    if (!terms.Contains(term))
      terms.Add(term);
  }

  /// <summary>The folders of a test project below its root, relative with <c>/</c>, build output left out.</summary>
  private static string[] Folders(string root, string project) {
    var directory = Path.Combine(root, project);
    return Directory.Exists(directory)
      ? [.. Directory.GetDirectories(directory, "*", SearchOption.AllDirectories)
        .Select(folder => Path.GetRelativePath(directory, folder).Replace('\\', '/'))
        .Where(folder => folder.Split('/')[0] is not ("bin" or "obj" or "TestResults"))
        .Order(StringComparer.Ordinal)]
      : [];
  }

  private static IEnumerable<string> Namespaces(string root, string path, Dictionary<string, string[]> folders, List<string> notices) {
    var slash = path.IndexOf('/');
    var first = slash < 0 ? path : path[..slash];
    if (_testProjects.Contains(first))
      return slash < 0 ? [] : TestFile(first, path[(slash + 1)..]);
    if (path.StartsWith(FeaturesFolder, StringComparison.Ordinal))
      return [Feature(root, path)];
    if (path.StartsWith(FixturesFolder, StringComparison.Ordinal)) {
      var name = path[FixturesFolder.Length..].Split('/')[0];
      var matches = Matching(folders, folder => string.Equals(folder.Split('/')[^1], name, StringComparison.OrdinalIgnoreCase));
      if (matches.Length == 0 && path.Length > FixturesFolder.Length + name.Length)
        notices.Add($"no test folder is named like the fixtures '{FixturesFolder}{name}'");
      return matches;
    }

    if (slash < 0 || !first.StartsWith("Polypiler.", StringComparison.Ordinal) || !File.Exists(Path.Combine(root, first, first + ".csproj")))
      return [];

    var area = first["Polypiler.".Length..];
    if (area.StartsWith("Core.", StringComparison.Ordinal))
      area = area["Core.".Length..];
    var segments = area.Split('.');
    var exact = string.Join('/', segments);
    var found = new List<string>();
    foreach (var (project, list) in folders) {
      var own = list.Contains(exact, StringComparer.Ordinal)
        ? [exact]
        : list.Where(folder => string.Equals(folder.Split('/')[^1], segments[^1], StringComparison.OrdinalIgnoreCase)).ToArray();
      found.AddRange(own.Select(folder => $"{project}.{folder.Replace('/', '.')}."));
    }

    if (found.Count == 0)
      notices.Add($"no test folder belongs to the project '{first}'; the push tier and the train run its tests");
    return found;
  }

  private static string[] Matching(Dictionary<string, string[]> folders, Func<string, bool> predicate)
    => [.. folders.SelectMany(pair => pair.Value.Where(predicate).Select(folder => $"{pair.Key}.{folder.Replace('/', '.')}."))];

  private static IEnumerable<string> TestFile(string project, string relative) {
    var cut = relative.LastIndexOf('/');
    if (cut >= 0) {
      var folder = relative[..cut];
      if (folder.Split('/')[0] is "bin" or "obj" or "TestResults")
        return [];
      return [$"{project}.{folder.Replace('/', '.')}."];
    }

    return relative.EndsWith(".cs", StringComparison.Ordinal) ? [$"{project}.{relative[..^".cs".Length]}"] : [];
  }

  /// <summary>The generated class of a feature file that still exists, else the namespace of its folder.</summary>
  private static string Feature(string root, string path) {
    var folders = path[FeaturesFolder.Length..].Split('/')[..^1];
    var name = string.Concat(folders.Select(folder => "." + char.ToUpperInvariant(folder[0]) + folder[1..]));
    var file = Path.Combine(root, path);
    var title = File.Exists(file) ? FeatureTitle().Match(File.ReadAllText(file)) : Match.Empty;
    return title.Success ? $"{FeatureNamespace}{name}.{FeatureClass(title.Groups[1].Value.Trim())}" : $"{FeatureNamespace}{name}.";
  }

  [GeneratedRegex(@"^[ \t]*Feature:[ \t]*([^\r\n]+)", RegexOptions.Multiline)]
  private static partial Regex FeatureTitle();

}
